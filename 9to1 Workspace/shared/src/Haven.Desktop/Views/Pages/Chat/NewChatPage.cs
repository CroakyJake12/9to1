using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Controls;
using Haven.Desktop.Events;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.HavenUI.GenerativeUi;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.Desktop.ViewModels;
using Haven.UI;
using Haven.UI.Components;
using Microsoft.Extensions.DependencyInjection;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Production Haven-native conversation surface. Avalonia owns only the platform host/window/file-picker boundary;
/// visible Chat composition, editing, transcript rendering, menus and generated UI live in Haven scene elements.
/// </summary>
public sealed partial class NewChatPage : UserControl, IDisposable, IAsyncDisposable
{
    private readonly HavenEventBus _bus;
    private readonly IConversationRepository _conversations;
    private readonly IOllamaClient _ollama;
    private readonly HomeModelSelectionSource? _homeModels;
    private readonly ChatSessionService _sessions;
    private readonly IConversationSafetyService _safety;
    private readonly IConversationVersioningService _versioning;
    private readonly IMessageAttachmentService? _messageAttachments;
    private readonly IConversationProductionRepository? _conversationProduction;
    private readonly UserPreferencesService _preferences;
    private readonly GenerativeUiEventRouter _genUiRouter;
    private readonly GenUiInstanceStore _genUiInstances;
    private readonly CalculatorTemplateRuntime _calculatorTemplate;
    private readonly StructuredFormTemplateRuntime _structuredFormTemplate;
    private readonly ChoicePromptTemplateRuntime _choicePromptTemplate;
    private readonly ChecklistTemplateRuntime _checklistTemplate;
    private readonly DataGridTemplateRuntime _dataGridTemplate;
    private readonly CardDeckTemplateRuntime _cardDeckTemplate;
    private readonly GraphTemplateRuntime _graphTemplate;
    private readonly TaskListTemplateRuntime _taskListTemplate;
    private readonly DashboardTemplateRuntime _dashboardTemplate;
    private readonly AssessmentTemplateRuntime _assessmentTemplate;
    private readonly WorkflowTemplateRuntime _workflowTemplate;
    private readonly CustomTemplateRuntime _customTemplate;
    private readonly ChatHavenScene _scene;
    private readonly IChatComposerInputPort _composerInput;    private readonly List<ChatMessage> _messages = [];
    private readonly Stack<ChatMessage> _redoMessages = [];
    private readonly HashSet<Guid> _streamingMessages = [];
    private readonly List<PromptDefinition> _activeInstructions = [];
    private readonly List<string> _attachedImages = [];
    private readonly Dictionary<string, string> _attachedContext = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MessageAttachment> _persistedAttachments = [];
    private readonly Dictionary<Guid, string> _attachmentSourcePaths = [];
    private readonly TaskAttachmentContext _taskAttachments = new();
    private readonly Dictionary<Guid, Guid> _progressOperations = [];
    private (long Generation, ChatAssistantUpdates Batch)? _liveAssistantUpdates;
    private (Guid Reply, ChatProgressClock Clock)? _liveBudget;
    private readonly Dictionary<Guid, long> _thinkingStartTick = [];
    private readonly Dictionary<Guid, long> _thinkingEndTick = [];
    private readonly Dictionary<(Guid MessageId, int SurfaceIndex), ChatGenUiSurfaceMount> _generatedSurfaces = [];
    private readonly ChatGenUiNativeControlResolver _genUiNativeResolver = new();
    private readonly List<ChatGenUiSurfaceMount> _originalGeneratedMounts = [];
    private readonly Dictionary<ChatGenUiSurfaceMount, Task> _originalGeneratedCloses = [];
    private readonly HashSet<Guid> _originalGeneratedInstanceIds = [];
    private readonly List<Exception> _originalGeneratedStopCauses = [];
    private DualModelChatController? _dual;
    private readonly Dictionary<(Guid MessageId, int SurfaceIndex), Guid> _generatedInstanceIds = [];
    private readonly Dictionary<(Guid MessageId, int SurfaceIndex), string> _generatedSignatures = [];
    private IReadOnlyList<CapabilityDefinition> _availableCapabilities = [];
    private IReadOnlyList<ModeDefinition> _availableApps = [];
    private ModeDefinition? _modeDefinition;
    private Conversation _conversation;
    private AgentDefinition? _activeAgent;
    private ChatActionMode? _chatActionModeOverride;
    private GenerativeUiResponseMode? _chatGenerativeUiResponseModeOverride;
    private string? _registeredContextOverride;
    private EffortLevel? _effortOverride;
    private Func<Guid, ModelOutcome?>? _readOutcome;
    private Action<Guid, ModelOutcome>? _bindTaskOutcome;

    internal void BindContentWidth(HavenLayoutPreferences<ConversationLayout>? preferences) =>
        _scene.BindContentWidth(preferences);

    internal void BindDiagnostics(HavenLayoutPreferences<ChatDiagnostics>? preferences) =>
        _scene.BindDiagnostics(preferences);

    internal void BindAppSuggestions(Func<ModeDefinition, bool> current) => _scene.BindAppSuggestions(current);

    internal void BindOutcomes(HomeModelOutcomes outcomes, AuthenticatedResourceActor actor, Guid tabId)
    {
        outcomes.Bind(actor, tabId, ConversationId);
        _readOutcome = conversation => outcomes.Read(actor, tabId, conversation);
        _bindTaskOutcome = (conversation, choice) => outcomes.Choose(actor, tabId, conversation, choice);
    }
    private ModelDescriptor? _selectedModel;
    private DesktopCloudModels? _profileContexts;
    internal DesktopCloudModels? ProfileContexts
    {
        get => _profileContexts;
        set
        {
            if (ReferenceEquals(value, _profileContexts)) return;
            _profileContexts = value;
            // A restored page may be bound to its profile after branch load.
            RefreshVisibleContextWindow();
        }
    }
    private (OriginalConversationTarget Target, ModelProviderIdentity Identity, int Limit)? _lastTurnContext;
    private bool _hasCommittedHomeRoute;
    private string? _committedHomeModelName;
    private long _modelSelectionRevision;
    private long _modelCatalogueGeneration;
    private IReadOnlyList<ModelDescriptor> _admittedCatalogue = Array.Empty<ModelDescriptor>();
    private bool _modelCatalogueCurrent;
    private string? _pendingInstruction;
    private bool _pendingInstructionPreservesDraft;
    private ChatMentionQuery? _activeMention;
    private CancellationTokenSource? _sendCancellation;
#if !ANDROID
    private BlitzWorkReference[] _blitzAttachments = [];
    internal IReadOnlyList<BlitzWorkReference> BlitzAttachments =>
        _sendCancellation is { IsCancellationRequested: false } && !WorkContextDetached && !IsTemporary
            ? _blitzAttachments : [];
#endif
    private readonly DispatcherTimer _sendProgressTimer;
    private bool _isSending;
    private bool _safetyLocked;
    private bool _isTaskMode;
    private bool _lastReportedHasStarted;
    private bool _disposed;
    private long _sendStartTick;
    private string? _projectionStatus;
    private ChatModelAvailability _modelAvailability = ChatModelAvailability.Unknown;
    private Exception? _modelAvailabilityCause;
    private ChatCanonicalPermissionWaitingObservation? _canonicalPermissionWaiting;
    private long _canonicalPermissionWaitingGeneration;
    private sealed record OrdinaryPermissionOwner(RemediationRequest Request, OriginalConversationTarget Target,
        Guid AssistantMessageId, CancellationTokenSource? OriginalSend = null);
    private const string WaitingForToolApproval = "Permission required for the next tool action. Review the available actions.";
    private ChatPermissionPresentation? _inlinePermissionPresentation;
    private readonly HashSet<Guid> _submittedInlinePermissionRequests = [];
    private readonly ChatPermissionCardCuiView _inlinePermissionCard;

    // Source-returned observation only. Neither this metadata nor its recorded
    // response state supplies a permission, continuation, retry or new-task grant.
    public ChatCanonicalPermissionWaitingObservation? CanonicalPermissionWaiting =>
        !_disposed && _conversation.Mode == HavenMode.Tasks &&
        _canonicalPermissionWaitingGeneration == _originalPresentationGeneration &&
        _canonicalPermissionWaiting?.CanonicalTaskContext.ContextId == _conversation.Id
            ? _canonicalPermissionWaiting : null;
    private ChatProjectionState _projectionState = ChatProjectionState.Empty;
    private bool _projectionDirty = true;

    public NewChatPage(
        HavenEventBus bus,
        IConversationRepository conversations,
        IOllamaClient ollama,
        ChatSessionService sessions,
        IConversationSafetyService safety,
        IConversationVersioningService versioning,
        UserPreferencesService preferences,
        GenerativeUiEventRouter genUiRouter,
        GenUiInstanceStore genUiInstances,
        CalculatorTemplateRuntime calculatorTemplate,
        StructuredFormTemplateRuntime structuredFormTemplate,
        ChoicePromptTemplateRuntime choicePromptTemplate,
        ChecklistTemplateRuntime checklistTemplate,
        DataGridTemplateRuntime dataGridTemplate,
        CardDeckTemplateRuntime cardDeckTemplate,
        GraphTemplateRuntime graphTemplate,
        TaskListTemplateRuntime taskListTemplate,
        DashboardTemplateRuntime dashboardTemplate,
        AssessmentTemplateRuntime assessmentTemplate,
        WorkflowTemplateRuntime workflowTemplate,
        CustomTemplateRuntime customTemplate,
        IMessageAttachmentService? messageAttachments = null,
        IConversationProductionRepository? conversationProduction = null,
        bool enableFreshChatTemporaryLifecycle = false,
        HomeModelSelectionSource? homeModels = null,
        CakeOS.Cui.Themes.CuiThemePreferenceContext? interfaceTheme = null,
        ISpeechOutputService? speechOutput = null,
        ICallCoordinator? callCoordinator = null)
    {
        _bus = bus;
        _conversations = conversations;
        _ollama = ollama;
        _homeModels = homeModels;
        _sessions = sessions;
        _safety = safety;
        _versioning = versioning;
        _messageAttachments = messageAttachments;
        _conversationProduction = conversationProduction;
        _preferences = preferences;
        _genUiRouter = genUiRouter;
        _genUiInstances = genUiInstances;
        _calculatorTemplate = calculatorTemplate;
        _structuredFormTemplate = structuredFormTemplate;
        _choicePromptTemplate = choicePromptTemplate;
        _checklistTemplate = checklistTemplate;
        _dataGridTemplate = dataGridTemplate;
        _cardDeckTemplate = cardDeckTemplate;
        _graphTemplate = graphTemplate;
        _taskListTemplate = taskListTemplate;
        _dashboardTemplate = dashboardTemplate;
        _assessmentTemplate = assessmentTemplate;
        _workflowTemplate = workflowTemplate;
        _customTemplate = customTemplate;
        _enableFreshChatTemporaryLifecycle = enableFreshChatTemporaryLifecycle;
        _conversation = CreateConversation(HavenMode.Chat);
        TrackUnpublishedFreshChat(_conversation);

        _inlinePermissionCard = new(new ChatPermissionCardBindings(CurrentInlinePermission, ResolveInlinePermissionAsync),
            new ChatQuestionCardBindings(CurrentInlineQuestion, ResolveInlineQuestionAsync), interfaceTheme);
        _scene = new ChatHavenScene(_genUiNativeResolver, interfaceTheme, interaction: _inlinePermissionCard);
        _speechOutput = speechOutput;
        _speechCallOwner = callCoordinator;
        _scene.SetReadingState(_speechOutput?.IsAvailable == true, null);
        AutomationProperties.SetAutomationId(this, "HavenNativeChatPage");
        AutomationProperties.SetName(this, "9to1-native Chat page");
        Scene = new HavenSceneControl(new HavenAvaloniaImageResolver(), _genUiNativeResolver)
        {
            Root = _scene.Root,
            // Transparent gaps between bubbles still belong to the transcript's wheel/touch region.
            Background = Avalonia.Media.Brushes.Transparent
        };
        AutomationProperties.SetAutomationId(Scene, "HavenNativeChatScene");
        AutomationProperties.SetName(Scene, "9to1-native Chat");
        _composerInput = _scene.Input;
        _originalWork = new NewChatOriginalWorkLifetime(StopOriginalPageAsync, CleanupOriginalPageAsync);
        Content = Scene;
        WireScene();
        _scene.ComposerView.BindFileDrop(AttachDroppedFiles);

        _firstDraftTimer.Tick += CheckpointFirstDraft;
        _sendProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sendProgressTimer.Tick += (_, _) => RunOriginalChatNotification(() =>
        {
            if (_originalWork.IsRetiring || !_isSending) return;
            RetireSettledApproval();
            RetireWithdrawnQuestionPresentation();
            var followLatest = IsFollowingLatest();
            foreach (var messageId in _streamingMessages.ToArray())
            {
                var message = _messages.FirstOrDefault(item => item.Id == messageId);
                DemandOriginalChatPublication();
                if (message is not null) RefreshMessage(message);
                DemandOriginalChatPublication();
            }
            ScrollToEndIfFollowing(followLatest);
        });

        RefreshResponseControls();
        RefreshVisualState();
        OriginalInitialization = InitialiseAsync();
    }

    // The factory must join this exact original before replacing its conversation target.
    internal Task OriginalInitialization { get; }

    public HavenSceneControl Scene { get; }

    /// <summary>Typed presentation-independent composer input port over the current owner's input.</summary>
    public IChatComposerInputPort ComposerInput => _composerInput;

    public event EventHandler? ModelChanged;
    /// <summary>Raised when the user asks to manage models from this chat (for example
    /// from the truthful unavailable-model state). The host routes it to the shared Home
    /// model manager/catalogue, preserving this conversation, draft, selection and focus.</summary>
    public event EventHandler? ManageLocalModelsRequested;
    /// <summary>Typed recovery action from the affected chat status. It never fabricates a
    /// model or changes the send gate. Home owns local models and provider setup.</summary>
    public void RequestManageLocalModels()
    {
        DemandOriginalChatCurrent();
        ManageLocalModelsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The actual recovery loader action-settlement pipeline for the currently shown
    /// recovery surface. The host joins this snapshot when routing a local-model recovery request so
    /// the navigation settles only after the real recovery action pipeline drains.</summary>
    public Task RecoveryActionSettlement => _scene.RecoveryActionSettlement;
    public event EventHandler? ConversationStateChanged;
    public event EventHandler<ChatProjectionStateChangedEventArgs>? ProjectionStateChanged;
    public event EventHandler<AddMenu.AddMenuAction>? AddActionSelected;
    public event EventHandler<AddMenuSelection>? AddCatalogItemSelected;
    public event EventHandler? AssistantCatalogueRequested;

    public string? SelectedModelName => _selectedModel?.Name;
    public string? SelectedModelLabel => _selectedModel?.Label;
    public ModelDescriptor? SelectedModel => _selectedModel;
    /// <summary>The actual model-client source this page discovers/sends through. Normal and
    /// Overlay chat must both receive the same routed <see cref="IProviderModelClient"/> from
    /// their factory composition; this exposes the bound instance for composition regression
    /// tests without granting callers an escape hatch to bypass routing.</summary>
    internal IOllamaClient ModelClientSource => _ollama;
    public IReadOnlyList<ModelDescriptor> AdmittedModels => _admittedCatalogue;
    /// <summary>Truthful availability of configured model discovery. Unavailable is a
    /// terminal degraded observation that survives Fresh/Restore; model-backed actions
    /// remain honestly disabled while unrelated draft/navigation work continues.</summary>
    public ChatModelAvailability ModelAvailability => _modelAvailability;
    public bool IsSafetyLocked => _safetyLocked;
    /// <summary>The exact actual discovery cause retained for inspection when
    /// <see cref="ModelAvailability"/> is Unavailable. Never a retirement failure.</summary>
    public Exception? ModelAvailabilityCause => _modelAvailabilityCause;
    internal void UseHostModelPicker() => _scene.UseHostModelPicker();
    public Guid ConversationId => _conversation.Id;
    internal bool DisplaysToolBranch(Guid conversation, Guid branch)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _originalWork.IsRetiring || _safetyLocked || conversation != _conversation.Id ||
            _conversation.IsTemporary || branch == Guid.Empty) return false;
        lock (_originalDraftGate)
            return _originalDraftBranches.GetValueOrDefault(conversation) == branch;
    }
    public Conversation CurrentConversation => _conversation;
    internal bool IsAssistantCatalogueOpen => !_disposed && !_originalWork.IsRetiring && _scene.IsAssistantCatalogueOpen;
    internal long AssistantCatalogueRequestGeneration => _scene.AssistantCatalogueRequestGeneration;
    public bool IsTemporary => _conversation.IsTemporary;
    internal bool HasSavedConversationRoute =>
        !_conversation.IsTemporary && !_unpublishedFreshChat.ContainsKey(_conversation.Id);
    public bool HasStarted => _messages.Count > 0 || _startedTemporaryLifecycle.ContainsKey(_conversation.Id);
    public string ActiveAgentName => _activeAgent?.Name ?? "No Agent (Default)";
    private bool PlanOnly => _activeInstructions.Any(item => item.Name == "Plan" && PromptCatalog.ControlTitle(item) != null);
    public ChatActionMode EffectiveChatActionMode => PlanOnly ||
        _chatOptions is not null && _conversation.Id == _chatOptions.Conversation.Id && CurrentHostedOptions() is null
        ? ChatActionMode.JustChat
        : _chatActionModeOverride ?? ChatActionMode.AllowBasicActions;
    public bool IsSending => _isSending || IsCompactingHere || LiveNativeTaskResume() is not null;

    /// <summary>Typed access to the current pending composer attachments owned by this page.</summary>
    public IReadOnlyList<MessageAttachment> PendingComposerAttachments => _persistedAttachments;

    public ChatProjectionState ProjectionState
    {
        get
        {
            if (_projectionDirty) RebuildProjectionState();
            return _projectionState;
        }
    }

    /// <summary>
    /// Requests cancellation through the same cancellation source used by the full Chat surface.
    /// Returns false when no response is currently cancellable.
    /// </summary>
    /// <summary>Requests the same queue-aware composer send operation owned by this page's scene.</summary>
    public void RequestComposerSend()
    {
        DemandOriginalChatCurrent();
        if (_originalWork.IsRetiring) return;
        _scene.HandleComposerSend();
    }

    private OriginalConversationTarget? _finishedTaskDiscussion;
    private bool IsFinishedTaskDiscussion => _finishedTaskDiscussion == CaptureOriginalConversationTarget() &&
        CanonicalPermissionWaiting is null && LiveNativeTaskResume() is null;

    public bool TryStopResponse()
    {
        if (_manualCompaction is { } compaction && compaction.Target == CaptureOriginalConversationTarget())
        {
            if (compaction.Stop.IsCancellationRequested) return false;
            SetProjectionStatus("Stopping context compaction…");
            compaction.Stop.Cancel();
            return true;
        }
        if (_conversation.Mode == HavenMode.Tasks && !IsFinishedTaskDiscussion)
        {
            if (!CanPauseNativeComposerTask()) return false;
            _ = PauseNativeComposerTaskAsync(); // Same retained pause driver; ACK alone changes the paused state.
            return true;
        }
        var cancellation = _sendCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested) return false;

        SetProjectionStatus("Stopping response…");
        _requestedResponseStop = cancellation;
        cancellation.Cancel();
        return true;
    }

    public void ConfigureMode(ModeDefinition mode) => RunOriginalChatTargetNotification(() => ConfigureModeOriginalTarget(mode));

    private void ConfigureModeOriginalTarget(ModeDefinition mode)
    {
        DemandOriginalChatCurrent();
        ArgumentNullException.ThrowIfNull(mode);
        if (HasStarted) throw new InvalidOperationException("A started conversation cannot be reassigned to another app.");
        ++_originalPresentationGeneration;
        _modeDefinition = mode;
        _isTaskMode = false;
        _conversation = CreateConversation(mode.BaseMode);
        TrackUnpublishedFreshChat(_conversation);
        RecordOriginalConversationTransition();
        _chatOptions = null;
        _legacyTaskOrigin = null;
        _chatActionModeOverride = null;
        _chatGenerativeUiResponseModeOverride = null;
        _scene.SetComposerPlaceholder(mode.Key switch
        {
            "imagine" => "Describe an image, style or visual concept",
            "present" => "Describe the presentation you want to create",
            "data" => "Attach data or ask 9to1 to analyse it",
            "vision" => "Attach an image and ask what you want to inspect",
            "play" => "Describe what you want to play, build or explore",
            "translate" => "Paste text and name the target language",
            "launcher" => "Find an app, project, command or recent item",
            _ => $"Ask 9to1 {mode.Name}"
        });
        SetProjectionStatus(mode.Description);
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ConfigureTaskMode() => RunOriginalChatTargetNotification(() => ConfigureTaskModeOriginalTarget());

    private void ConfigureTaskModeOriginalTarget()
    {
        DemandOriginalChatCurrent();
        if (HasStarted) throw new InvalidOperationException("A started conversation cannot be reassigned to Tasks.");
        ++_originalPresentationGeneration;
        _isTaskMode = true;
        _modeDefinition = null;
        _conversation = CreateConversation(HavenMode.Tasks);
        RecordOriginalConversationTransition();
        _chatOptions = null;
        _legacyTaskOrigin = null;
        _chatActionModeOverride = null;
        _chatGenerativeUiResponseModeOverride = null;
        _scene.SetComposerPlaceholder("Describe your task");
        _scene.SetTaskMode(true);
        SetProjectionStatus(CanUseSelectedModel ? null : "Choose a model in the toolbar to start a task.");
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectModel(ModelDescriptor model)
    {
        DemandOriginalChatCurrent();
        ArgumentNullException.ThrowIfNull(model);
        _modelSelectionRevision++;
        _hasCommittedHomeRoute = false;
        _appliedHomeModelProjection = null;
        _committedHomeModelName = null;
        // A ModelDescriptor argument carries no current discovery provenance. Bind the
        // selection to the CURRENT successful catalogue snapshot: a name still offered by the
        // latest discovery adopts that exact snapshot entry, while a removed/stale descriptor
        // from an older picker is recorded as the user's configuration only and can never
        // promote Unknown/Discovering/Unavailable or become actionable on raw identity alone.
        var admitted = _modelCatalogueCurrent ? AdmittedCatalogueEntry(model) : null;
        _selectedModel = admitted ?? model;
        if (admitted is not null)
        {
            _modelAvailability = ChatModelAvailability.Available;
            _modelAvailabilityCause = null;
        }
        _preferences.SetModelDefaults(model.Name, _preferences.DefaultEffort);
        RestoreModelAvailabilityStatus();
        PresentConversationHeader();
        ModelChanged?.Invoke(this, EventArgs.Empty);
        // Choosing a working model changes only the model-backed send gate: the transcript is
        // unchanged and RestoreModelAvailabilityStatus already published the projection, so a
        // transcript re-sync here would queue unrelated background scroll publication work.
        PublishOriginalModelGateVisual();
        TrySubmitPendingInstruction();
    }

    public Task RefreshModelsAsync() => RunChatOriginalAsync(() => RefreshModelsOriginalBodyAsync());

    private async Task RefreshModelsOriginalBodyAsync()
    {
        var original = RequireChatOriginal();
        var catalogueGeneration = Interlocked.Increment(ref _modelCatalogueGeneration);
        _modelAvailability = ChatModelAvailability.Discovering;
        _modelCatalogueCurrent = false;
        // Publish the truthful held state through the SAME owned page work BEFORE awaiting the
        // provider. An enabled Send control must not remain visually enabled during a held
        // retry merely because the backend would still refuse to dispatch. This publishes ONLY
        // the send gate: the full RefreshVisualState also re-syncs the transcript, which would
        // queue unrelated background scroll publication work on a retry that changed no message.
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (catalogueGeneration != Volatile.Read(ref _modelCatalogueGeneration)) return;
            _modelSelectionRevision++;
            ModelChanged?.Invoke(this, EventArgs.Empty);
            PublishOriginalModelGateVisual();
        }));
        // Baseline direct provider route: the canonical shared Dulche/default runtime
        // catalogue (DulcheErrorCode.ProviderUnavailable at its own typed boundary) remains
        // the wider, still-open gate. Only a demonstrably expected provider connectivity or
        // HTTP-status failure is a terminal availability observation; every other fault,
        // including cancellation, keeps its existing refusal and retirement semantics.
        var outcome = await original.ObserveTerminalAsync(_ollama.GetModelsAsync(original.Token)).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            // Classify the COMPLETE terminal payload. Any unexpected, cancellation or
            // cleanup sibling keeps the whole settlement blocking with its exact identity;
            // a mixture is not permission to erase it behind an expected transport cause.
            var decision = ChatModelDiscoveryPolicy.Classify(outcome.Causes);
            if (decision.Blocking)
            {
                foreach (var cause in decision.Causes) original.Retain(cause);
                ExceptionDispatchInfo.Capture(decision.Causes[0]).Throw();
            }

            var configuredFailureHome = await ResolveConfiguredHomeAsync(original.Token);
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                if (catalogueGeneration != Volatile.Read(ref _modelCatalogueGeneration)) return;
                _modelAvailabilityCause = decision.Cause;
                _modelSelectionRevision++;
                if (configuredFailureHome is not null && TryHomeModelName(configuredFailureHome, out var configuredFailureName))
                {
                    // Keep the saved route name visible in the header/top-bar even when model
                    // discovery itself failed; send stays unavailable because no catalogue
                    // admitted this configured model.
                    ApplyConfiguredHomeFallbackOriginalUi(configuredFailureHome, configuredFailureName);
                }
                else
                {
                    _modelAvailability = ChatModelAvailability.Unavailable;
                    SetProjectionStatus(ModelUnavailableStatus);
                }
                ModelChanged?.Invoke(this, EventArgs.Empty);
                PublishOriginalModelGateVisual();
            }));
            return;
        }

        var models = outcome.Value ?? [];
        string? homeDefault = null;
        var configuredHome = await ResolveConfiguredHomeAsync(original.Token);
        if (configuredHome is not null) TryHomeModelName(configuredHome, out homeDefault);
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (catalogueGeneration != Volatile.Read(ref _modelCatalogueGeneration)) return;
            // Bind every later selection/admission to THIS successful catalogue snapshot.
            // An older picker's removed descriptor is no longer a member and stays unusable.
            _admittedCatalogue = models;
            _modelCatalogueCurrent = true;
            _modelSelectionRevision++;
            if (_hasCommittedHomeRoute)
            {
                _selectedModel = models.FirstOrDefault(model => string.Equals(model.Name, _committedHomeModelName, StringComparison.Ordinal)) ??
                    (string.IsNullOrWhiteSpace(_committedHomeModelName) || _appliedHomeModelProjection is null
                        ? null : ConfiguredModelDescriptor(_committedHomeModelName, _appliedHomeModelProjection));
            }
            else if (_selectedModel is null && homeDefault is not null)
            {
                var admittedHome = models.FirstOrDefault(model => string.Equals(model.Name, homeDefault, StringComparison.Ordinal));
                if (admittedHome is not null)
                {
                    _selectedModel = admittedHome;
                    _hasCommittedHomeRoute = true;
                    _appliedHomeModelProjection = configuredHome;
                    _committedHomeModelName = homeDefault;
                }
                else if (configuredHome is not null)
                    ApplyConfiguredHomeFallbackOriginalUi(configuredHome, homeDefault);
            }
            else
            {
                _selectedModel = ChatModelInventoryCache.Select(models, _selectedModel, _preferences.DefaultModel);
            }
            var admittedSelected = _selectedModel is null ? null : AdmittedCatalogueEntry(_selectedModel);
            _modelAvailability = admittedSelected is null ? ChatModelAvailability.Unavailable : ChatModelAvailability.Available;
            _modelAvailabilityCause = null;
            SetProjectionStatus(_selectedModel is null
                ? models.Any(model => model.Supports(ToolCapability.Text)) ? "Choose a model to send a message." : NoTextModelStatus
                : _modelAvailability == ChatModelAvailability.Unavailable
                    ? "The selected model is unavailable. Refresh the model list or choose another model."
                    : null);
            PresentConversationHeader();
            ModelChanged?.Invoke(this, EventArgs.Empty);
            // A catalogue read changes only the model-backed send gate. The transcript is
            // unchanged, so re-syncing it here would queue unrelated background scroll
            // publication work; SetProjectionStatus already published the projection.
            PublishOriginalModelGateVisual();
            TrySubmitPendingInstruction();
        }));
    }

    private string ModelUnavailableStatus => _selectedModel is not null || _hasCommittedHomeRoute
        ? "Couldn’t reach the selected model. Your draft will stay here."
        : _modelCatalogueCurrent
            ? _admittedCatalogue.Any(model => model.Supports(ToolCapability.Text))
                ? "Choose a model to send a message." : NoTextModelStatus
            : "Couldn’t load the model list. Your draft will stay here.";

    private const string NoTextModelStatus = "Add a model or connect a provider to start chatting.";

    /// <summary>Restores the terminal model-availability status without clearing a
    /// truthful unavailable observation. Transient projection status is still reset;
    /// only the persisted degraded availability survives Fresh/Restore.</summary>
    private void RestoreModelAvailabilityStatus() =>
        SetProjectionStatus(_modelAvailability == ChatModelAvailability.Unavailable ? ModelUnavailableStatus : null);

    /// <summary>Model-backed actions require a retained selection that is STILL a member of
    /// the latest successfully admitted catalogue snapshot, plus POSITIVE current availability.
    /// A held retry (Discovering), a degraded read (Unavailable) and a removed/stale descriptor
    /// handed back by an older picker all keep refusal semantics, while the selected
    /// configuration and composer draft are preserved.</summary>
    private bool CanUseSelectedModel =>
        _modelAvailability == ChatModelAvailability.Available && _selectedModel is { } selected &&
        AdmittedCatalogueEntry(selected) is not null;

    /// <summary>The latest successfully admitted catalogue snapshot; empty until a discovery
    /// read actually succeeds, so no selection is actionable before a real admission.</summary>
    private ModelDescriptor? AdmittedCatalogueEntry(ModelDescriptor model) =>
        ChatModelInventoryCache.Select(_admittedCatalogue, model, null);

    private void SetModelGateStatus(string connectingStatus) => SetProjectionStatus(
        _modelAvailability == ChatModelAvailability.Unavailable ? ModelUnavailableStatus : connectingStatus);

    public void Submit(string instruction) => _ = SubmitOriginalInstructionAsync(instruction);

    private void PresentConversationHeader()
    {
        _scene.SetConversationHeader(CaptureOriginalConversationTarget(),
            _conversation.Title, SelectedModelLabel, _conversation.IsTemporary);
        if (_conversation.Mode == HavenMode.Study && _messages.Count == 0) _scene.SetStudyWelcome(_conversation.LessonId is not null);
        PresentTranslation();
    }

    public void FocusComposer()
    {
        DemandOriginalChatCurrent();
        _composerInput.Focus();
    }

    internal Func<CancellationToken, Task<ChatAppReference>>? WorkContext { get; set; }
    internal bool WorkContextDetached { get; private set; }
    internal bool HasWorkDraft => !string.IsNullOrWhiteSpace(_composerInput.Text);
    internal void AttachWorkReference(ChatAppReference reference)
    {
        DemandOriginalChatCurrent();
        if (IsSending || IsTemporary) throw new InvalidOperationException();
        WorkContextDetached = false;
        _appReferences.RemoveAll(item => item.TabId == reference.TabId);
        _appReferences.Add(reference);
        RefreshAttachmentStatus();
        FocusComposer();
    }

    public void SetDraft(string instruction)
    {
        DemandOriginalChatCurrent();
        if (SavedOrganisationPending)
            throw new InvalidOperationException("Wait for this saved conversation action to finish before changing its draft.");
        _composerInput.Text = instruction ?? string.Empty;
        _composerInput.PlaceCaretAtEnd();
        FocusComposer();
    }

    public void ConfigureRegisteredContext(string? context, EffortLevel? effortOverride = null)
    {
        DemandOriginalChatCurrent();
        if (HasStarted) throw new InvalidOperationException("A started conversation cannot change its registered workspace context.");
        _registeredContextOverride = string.IsNullOrWhiteSpace(context) ? null : context.Trim();
        _effortOverride = effortOverride;
    }

    public Task AssignSpaceAsync(Guid? spaceId) => RunChatOriginalAsync(() => AssignSpaceOriginalBodyAsync(spaceId));

    private async Task AssignSpaceOriginalBodyAsync(Guid? spaceId)
    {
        _conversation = _conversation with { SpaceId = spaceId, UpdatedAt = DateTimeOffset.UtcNow };
        if (!_conversation.IsTemporary)
            await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(_conversation, RequireChatOriginal().Token));
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ShowAddMenu()
    {
        DemandOriginalChatCurrent();
        _scene.ShowAddMenu();
    }

    public Task RegenerateLatestAsync() => RunChatOriginalAsync(() => RegenerateLatestOriginalBodyAsync());

    private async Task RegenerateLatestOriginalBodyAsync()
    {
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.regenerate"))) return;
        var response = _messages.LastOrDefault(message => message.Role == MessageRole.Assistant);
        if (response is not null) await AwaitChatOriginalAsync(RegenerateResponseAsync(response, ResponseRegenerationMode.Here));
    }

    public Task BranchLatestAsync() => RunChatOriginalAsync(() => BranchLatestOriginalBodyAsync());

    private async Task BranchLatestOriginalBodyAsync()
    {
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.branch"))) return;
        var through = _messages.LastOrDefault();
        if (through is not null) await AwaitChatOriginalAsync(BranchIntoNewChatAsync(through));
    }

    public Task UndoLatestAsync() => RunChatOriginalAsync(() => UndoLatestOriginalBodyAsync());

    private async Task UndoLatestOriginalBodyAsync()
    {
        if (_isSending)
        {
            SetProjectionStatus("Stop the current response before undoing a message.");
            return;
        }
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.undo"))) return;
        if (_messages.Count == 0)
        {
            SetProjectionStatus("There is no message to undo.");
            return;
        }

        var message = _messages[^1];
        try
        {
            if (!_conversation.IsTemporary)
                await AwaitChatOriginalAsync(_conversations.DeleteMessageAsync(_conversation.Id, message.Id, RequireChatOriginal().Token));
            _messages.RemoveAt(_messages.Count - 1);
            _redoMessages.Push(message);
            RefreshMessages();
            SetProjectionStatus("Undid the latest message. Use Redo to restore it.");
            ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or IOException)
        {
            RetainHandledOriginalChatCause(exception);
            SetProjectionStatus("The latest message could not be undone: " + exception.Message);
        }
    }

    public Task RedoLatestAsync() => RunChatOriginalAsync(() => RedoLatestOriginalBodyAsync());

    private async Task RedoLatestOriginalBodyAsync()
    {
        if (_isSending)
        {
            SetProjectionStatus("Stop the current response before redoing a message.");
            return;
        }
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.redo"))) return;
        if (_redoMessages.Count == 0)
        {
            SetProjectionStatus("There is no undone message to restore.");
            return;
        }

        var message = _redoMessages.Peek();
        try
        {
            if (!_conversation.IsTemporary)
                await AwaitChatOriginalAsync(_conversations.AddMessageAsync(message, RequireChatOriginal().Token));
            _messages.Add(message);
            _redoMessages.Pop();
            RefreshMessages();
            SetProjectionStatus("Restored the latest undone message.");
            ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or IOException)
        {
            RetainHandledOriginalChatCause(exception);
            SetProjectionStatus("The message could not be restored: " + exception.Message);
        }
    }

    public Task CompactContextAsync() => RunChatOriginalAsync(() => CompactContextOriginalBodyAsync());

    public void StartFreshConversation(Guid? chatGroupId = null) => RunOriginalChatTargetNotification(() => StartFreshConversationOriginalTarget(chatGroupId));

    private void StartFreshConversationOriginalTarget(Guid? chatGroupId = null)
    {
        DemandOriginalChatCurrent();
        if (_enableFreshChatTemporaryLifecycle && (_modeDefinition?.BaseMode ?? HavenMode.Chat) == HavenMode.Chat)
        {
            _ = StartFreshConversationAsync(chatGroupId);
            return;
        }
        ResetToFreshConversation(_modeDefinition?.BaseMode ?? HavenMode.Chat, chatGroupId, null);
        _ = PersistFreshConversationAsync(_conversation);
        NotifyFreshConversationReady();
    }

    public Task StartFreshConversationAsync(Guid? chatGroupId = null) => RunChatOriginalAsync(() => StartFreshConversationOriginalBodyAsync(chatGroupId));

    private async Task StartFreshConversationOriginalBodyAsync(Guid? chatGroupId = null)
    {
        // Flush the outgoing conversation's exact draft snapshot BEFORE Fresh replaces it; a
        // real write failure aborts the transition, and a new conversation starts empty.
        var outgoing = CaptureOriginalDraftTransition();
        await FlushOriginalConversationDraftAsync(outgoing);
        if (AcknowledgesDisplayedDraft(outgoing))
            ClearOriginalComposerDraft();
        ResetToFreshConversation(_modeDefinition?.BaseMode ?? HavenMode.Chat, chatGroupId, null);
        CommitOriginalDraftTransitionOwnership(_conversation, outgoing);
        if (!_unpublishedFreshChat.ContainsKey(_conversation.Id))
            await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(_conversation, RequireChatOriginal().Token));
        NotifyFreshConversationReady();
    }

    public Task StartFreshConversationAsync(HavenMode mode, Guid? containerId, Guid? lessonId = null, Guid? spaceId = null) => RunChatOriginalAsync(() => StartFreshConversationOriginalBodyAsync(mode, containerId, lessonId, spaceId));

    internal Task StartStudyConversationAsync(Guid? subjectId, Guid? lessonId, string? subject, string? topic,
        string? lessonDraft = null) =>
        RunChatOriginalAsync(async () =>
        {
            var title = string.IsNullOrWhiteSpace(topic) ? subject : $"{subject} · {topic}";
            await StartFreshConversationOriginalBodyAsync(HavenMode.Study, subjectId, lessonId, SpaceRegistry.StudySpaceId, title);
            // The learner can edit or discard this prompt. Never send implicitly
            // or treat user-authored topic names as privileged instructions.
            if (!string.IsNullOrWhiteSpace(lessonDraft)) SetDraft(lessonDraft);
            else if (!string.IsNullOrWhiteSpace(subject))
                SetDraft($"Help me study {subject}. Walk me through an example, then ask me one question.");
        });

    private async Task StartFreshConversationOriginalBodyAsync(HavenMode mode, Guid? containerId, Guid? lessonId = null, Guid? spaceId = null, string? title = null)
    {
        var outgoing = CaptureOriginalDraftTransition();
        await FlushOriginalConversationDraftAsync(outgoing);
        if (AcknowledgesDisplayedDraft(outgoing))
            ClearOriginalComposerDraft();
        ResetToFreshConversation(mode, containerId, lessonId, spaceId, title);
        CommitOriginalDraftTransitionOwnership(_conversation, outgoing);
        if (!_unpublishedFreshChat.ContainsKey(_conversation.Id))
            await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(_conversation, RequireChatOriginal().Token));
        NotifyFreshConversationReady();
    }

    public void SetAddCatalogue(
        IReadOnlyList<AgentDefinition> agents,
        IReadOnlyList<CapabilityDefinition> capabilities,
        IReadOnlyList<PromptDefinition> instructions,
        IReadOnlyList<ModeDefinition> apps)
    {
        DemandOriginalChatCurrent();
        _availableCapabilities = capabilities ?? [];
        _availableApps = apps ?? [];
        _availableAgents = agents ?? [];
        _availableInstructions = instructions ?? [];
        _scene.SetCatalogue(_availableAgents, _availableCapabilities, _availableInstructions, _availableApps);
        _catalogueReady = true;
        ResolveDraftCatalogue();
    }

    public void SetAssistantCatalogue(IReadOnlyList<AssistantDefinitionSnapshot>? assistants, string? unavailableMessage = null)
    {
        if (_disposed || _originalWork.IsRetiring) return;
        DemandOriginalChatCurrent();
        _scene.SetAssistantCatalogue(assistants, unavailableMessage);
    }

    public Task LoadConversationAsync(Conversation conversation) => AdmitOriginalConversationLoad(conversation);

    private async Task LoadConversationOriginalBodyAsync(Conversation conversation, OriginalDraftTransition? outgoing)
    {
        DemandOriginalChatPublication();
        RetireOriginalInitialTaskPresentationsForNewTarget();
        // The composer text belongs to the conversation that was current before this admitted
        // transition. Its exact snapshot/revision was captured AT ADMISSION (before any target
        // change). Durability is acknowledged BEFORE the replacement commits; a real write
        // failure aborts the transition with the outgoing text, composer and target intact.
        _originalDraftRestoreConversationId = conversation.Id;
        _originalDraftRestoreRevision = outgoing?.Revision ?? Volatile.Read(ref _originalComposerRevision);
        if (outgoing is { } outbound)
        {
            try
            {
                // Durability of the outgoing text/attachments is acknowledged BEFORE any
                // replacement commits. A real write failure aborts the whole transition.
                await FlushOriginalConversationDraftAsync(outbound);
            }
            catch
            {
                // Abort as a real transition failure: restore the exact outgoing target and
                // composer ownership, and leave the composer text untouched, so a failed draft
                // write can never leave the page pointing at a chat whose draft was never made
                // durable.
                if (_conversation.Id == conversation.Id)
                {
                    _conversation = outbound.Outgoing.Target;
                    _originalDraftInputOwner = outbound.Outgoing.Target;
                    ++_originalPresentationGeneration;
                    _originalDraftRestoreConversationId = outbound.Outgoing.Target.Id;
                }
                throw;
            }
            // Only text the flush genuinely ACKNOWLEDGED may be cleared, and ownership only moves
            // to the incoming conversation when the composer really is empty: newer typing (or a
            // failed send's restored text) keeps its own outgoing owner.
            if ((outbound.Outgoing.Target.Id != conversation.Id || UsesExactOriginalDraftWrite(conversation)) &&
                AcknowledgesDisplayedDraft(outbound))
                // An explicit same-id reopen must also restore its newly admitted
                // durable value. Never replace the baseline while retaining a stale
                // nonempty composer from the superseded owner.
                ClearOriginalComposerDraft();
            CommitOriginalDraftTransitionOwnership(conversation, outbound);
            if (outbound.Outgoing.Target.IsTemporary && outbound.Outgoing.Target.Id != conversation.Id)
                _temporaryCompactions.Remove(outbound.Outgoing.Target.Id);
        }
        _scene.ComposerView.Bindings.WithdrawDocument();
        _temporaryCheckpoint = null;
        _activeAgent = null;
        _activeInstructions.Clear();
        _chatOptions = null;
        _legacyTaskOrigin = null;
        _chatActionModeOverride = null;
        _chatGenerativeUiResponseModeOverride = null;
        _registeredContextOverride = null;
        _effortOverride = null;
        _attachedImages.Clear();
        _attachedContext.Clear();
        _appReferences.Clear();
        _pendingAttachmentIds.Clear();
        _persistedAttachments.Clear();
        _attachmentSourcePaths.Clear();
        _taskAttachments.Clear();
        CancelFirstDraftCheckpoint();
        _composerInput.RestoreInline([]);
        ResetDraftCatalogue();
        _pendingInstruction = null;
        _pendingInstructionPreservesDraft = false;
        RefreshResponseControls();
        _redoMessages.Clear();
        _messages.Clear();
        _recoveredTools = RecoveredToolActivities.Empty;
        ClearResponseFailureOriginalUi();
        var presentation = UsesSharedPersistedChatSnapshot(conversation)
            ? await AwaitChatOriginalAsync(ReadOriginalPersistedChatSnapshotAsync(conversation, waitForDraftWrites: true))
            : null;
        if (presentation is null)
            _messages.AddRange(await AwaitChatOriginalAsync(_conversations.GetMessagesAsync(conversation.Id, RequireChatOriginal().Token)));
        _finishedTaskDiscussion = conversation.Mode == HavenMode.Tasks &&
            await AwaitChatOriginalAsync(_sessions.CanDiscussFinishedTaskAsync(conversation, RequireChatOriginal().Token))
                ? CaptureOriginalConversationTarget() : null;
        // Restoring an Agent route already has an identity and a draft. Project
        // its mode without creating a second conversation via ConfigureTaskMode.
        if (_modeDefinition is null)
        {
            _isTaskMode = conversation.Mode == HavenMode.Tasks && _finishedTaskDiscussion is null;
            _scene.SetTaskMode(_isTaskMode);
            _scene.SetComposerPlaceholder(_isTaskMode ? "Describe your task" : "Ask anything");
        }
        if (presentation is null) RestorePersistedResponseFailureOriginalUi();
        await AwaitChatOriginalAsync(LoadPendingPersistedAttachmentsAsync(conversation, presentation));
        RefreshAttachmentStatus();
        await AwaitChatOriginalAsync(RefreshSafetyStateAsync());
        if (presentation is not null)
        {
            // Do not publish the retained transcript after an asynchronous safety/
            // attachment read if its actual branch or conversation revision changed.
            // The draft restore already checked its own exact revision; newer user
            // typing after that point is not grounds to overwrite the composer.
            await AwaitChatOriginalAsync(DemandOriginalPersistedSnapshotCurrentAsync(presentation, conversation, requireDraftRevision: false));
            DemandOriginalChatPublication();
            _conversation = presentation.Conversation;
            RestoreHostedOptions(presentation);
            _recoveredTools = presentation.RecoveredTools;
            _messages.AddRange(presentation.Messages);
            RestorePersistedResponseFailureOriginalUi();
        }
        _scene.FollowRestoredTranscript();
        RefreshMessages();
        await AwaitChatOriginalAsync(RefreshContextEntriesAsync());
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        FocusComposer();
    }

    public void ApplyAddSelection(AddMenuSelection selection)
    {
        DemandOriginalChatCurrent();
        switch (selection.Item)
        {
            case AgentDefinition agent:
                _activeAgent = agent;
                RefreshAttachmentStatus();
                ShowComposerDiagnostic($"{agent.Name} selected.");
                break;
            case CapabilityDefinition capability:
                AttachCapability(capability);
                break;
            case PromptDefinition instruction:
                if (_activeInstructions.All(item => item.Id != instruction.Id)) _activeInstructions.Add(instruction);
                RefreshAttachmentStatus();
                ShowComposerDiagnostic($"{PromptCatalog.DisplayName(instruction)} added.");
                break;
            case ChatActionMode actionMode:
                if (_chatOptions is not null && _chatOptions.Conversation.Id == _conversation.Id)
                    throw new InvalidOperationException("Save changes in chat options.");
                _chatActionModeOverride = actionMode;
                SetProjectionStatus($"{ActionModeLabel(actionMode)} for this chat.");
                break;
            case GenerativeUiResponseMode responseMode:
                if (_chatOptions is not null && _chatOptions.Conversation.Id == _conversation.Id)
                    throw new InvalidOperationException("Save changes in chat options.");
                _chatGenerativeUiResponseModeOverride = responseMode;
                SetProjectionStatus($"{VisualResponseModeLabel(responseMode)} for this chat.");
                break;
            case ModeDefinition app:
                _taskAttachments.AttachApp(app);
                ShowComposerDiagnostic($"{app.Name} attached to this chat.");
                RefreshAttachmentStatus();
                break;
        }
        if (selection.Item is AgentDefinition or PromptDefinition or ModeDefinition)
            RememberDraftCatalogue();
        RefreshResponseControls();
    }

    public bool IsCapabilityAttached(Guid capabilityId) => _taskAttachments.IsCapabilityAttached(capabilityId);

    public void ToggleCapability(CapabilityDefinition capability)
    {
        DemandOriginalChatCurrent();
        if (_taskAttachments.IsCapabilityAttached(capability.Id))
        {
            _taskAttachments.RemoveCapability(capability.Id);
            RefreshAttachmentStatus();
            RememberDraftCatalogue();
            ShowComposerDiagnostic($"{capability.Name} removed from this chat context.");
            return;
        }
        AttachCapability(capability);
    }

    public void AttachSnapshot(TaskAttachmentSnapshot snapshot)
    {
        DemandOriginalChatCurrent();
        _taskAttachments.AttachSnapshot(snapshot);
        RefreshAttachmentStatus();
        RememberDraftCatalogue();
        _ = AddFilesAsync(snapshot.Files);
    }

    private bool _choosingFiles;

    public Task AddFileAsync() => RunChatOriginalAsync(AddFileOriginalBodyAsync);

    private ValueTask AttachDroppedFiles(string[] paths) => new(RunChatOriginalAsync(async () =>
    {
        if (_choosingFiles || _safetyLocked || _isSending)
        {
            _scene.SetStatus("Wait until the current action finishes, then drop your files again.");
            return;
        }
        if (_conversation.IsTemporary)
        {
            _scene.SetStatus("Turn off Temporary chat to keep files in this conversation.");
            return;
        }
        _choosingFiles = true;
        try
        {
            _scene.HideAddMenu();
            await AwaitChatOriginalAsync(ImportComposerSelectionAsync(paths, _activeMention, _composerInput.Text));
        }
        finally { _choosingFiles = false; }
    }));

    private async Task ImportComposerSelectionAsync(string[] paths, ChatMentionQuery? mention, string draft)
    {
        var previousCount = _pendingAttachmentIds.Count + _taskAttachments.Files.Count();
        await AwaitChatOriginalAsync(AddFilesAsync(paths));
        DemandOriginalChatPublication();
        if (mention is not null && _activeMention == mention && _composerInput.Text == draft &&
            _pendingAttachmentIds.Count + _taskAttachments.Files.Count() > previousCount)
            ConsumeActiveMention();
    }

    private async Task AddFileOriginalBodyAsync()
    {
        if (_choosingFiles) return;
        if (_conversation.IsTemporary && _messageAttachments is not null)
        {
            _scene.SetStatus("Turn off Temporary chat to keep files in this conversation.");
            return;
        }
        var window = TopLevel.GetTopLevel(this);
        var storage = window?.StorageProvider;
        if (storage?.CanOpen != true)
        {
            _scene.SetStatus("The file picker isn’t available in this window.");
            return;
        }
        _choosingFiles = true;
        var mention = _activeMention;
        var draft = _composerInput.Text;
        try
        {
            IReadOnlyList<IStorageFile> files;
            try
            {
                files = await AwaitChatOriginalAsync(storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Add files to this chat",
                    AllowMultiple = true
                }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                RetainHandledOriginalChatCause(error);
                DemandOriginalChatPublication();
                _scene.SetStatus("Couldn’t open the picker. Check your file access and try again.");
                return;
            }
            try
            {
                DemandOriginalChatPublication();
                if (files.Count == 0) return;
                if (!ReferenceEquals(window, TopLevel.GetTopLevel(this)))
                {
                    _scene.SetStatus("This chat moved. Choose the files again from its current window.");
                    return;
                }
                var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
                if (paths.Length == 0)
                {
                    _scene.SetStatus("Choose a file that’s available on this device.");
                    return;
                }
                await AwaitChatOriginalAsync(ImportComposerSelectionAsync(paths, mention, draft));
                if (paths.Length != files.Count)
                    _scene.SetStatus("Some selections weren’t available locally. Review the attached files before sending.");
            }
            finally { foreach (var file in files) file.Dispose(); }
        }
        finally { _choosingFiles = false; }
    }

    public Task AddFilesAsync(IEnumerable<string> paths) => RunChatOriginalAsync(() => AddFilesOriginalBodyAsync(paths));

    private async Task AddFilesOriginalBodyAsync(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var selected = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        if (selected.Length == 0) return;

        if (_messageAttachments is null)
        {
            await AwaitChatOriginalAsync(AddFilesLegacyFallbackAsync(selected));
            return;
        }

        if (_conversation.IsTemporary)
        {
            _scene.SetStatus("Files are not persisted in a temporary chat. Turn off Temporary Chat before attaching files.");
            return;
        }

        try
        {
            if (UsesExactOriginalDraftWrite(_conversation))
            {
                // A picker and the debounce can finish together. Never create
                // a second root while the first-draft transaction is pending.
                CheckpointFirstDraft(null, EventArgs.Empty);
                if (_firstDraftWrite is { IsCompleted: false } checkpoint)
                    await AwaitChatOriginalAsync(checkpoint);
                var target = _conversation;
                var actual = await AwaitChatOriginalAsync(_conversations.GetAsync(target.Id, RequireChatOriginal().Token));
                if (actual is not null)
                    ConversationPresentationReader.DemandSameScope(target, actual);
                else
                {
                    bool locallyMinted;
                    lock (_originalDraftGate) locallyMinted = _locallyMintedDraftIdentities.Contains(target.Id);
                    if (!locallyMinted) throw new InvalidOperationException("The originally opened conversation no longer exists.");
                    await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(target, RequireChatOriginal().Token));
                }
            }
            else await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(_conversation, RequireChatOriginal().Token));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            RetainHandledOriginalChatCause(exception);
            _scene.SetStatus("This chat could not be saved before attaching files: " + exception.Message);
            return;
        }

        Guid? branchId;
        try
        {
            branchId = await AwaitChatOriginalAsync(EnsureAttachmentBranchAsync(RequireChatOriginal().Token));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            RetainHandledOriginalChatCause(exception);
            _scene.SetStatus("This chat could not prepare attachment persistence: " + exception.Message);
            return;
        }

        var added = 0;
        var failed = 0;
        foreach (var path in selected)
        {
            try
            {
                var attachment = await AwaitChatOriginalAsync(_messageAttachments.ImportAsync(
                    _conversation.Id,
                    messageId: null,
                    branchId,
                    path,
                    options: null,
                    RequireChatOriginal().Token));
                _pendingAttachmentIds.Add(attachment.Id);
                _persistedAttachments.RemoveAll(item => item.Id == attachment.Id);
                _persistedAttachments.Add(attachment);
                _attachmentSourcePaths[attachment.Id] = path;
                _taskAttachments.AttachFiles([path]);
                added++;
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                RetainHandledOriginalChatCause(exception);
                failed++;
                _scene.SetStatus($"Could not attach {Path.GetFileName(path)}: {exception.Message}");
            }
        }

        await AwaitChatOriginalAsync(RefreshPersistedAttachmentPromptContextAsync());
        if (added > 0)
        {
            // A successful attachment import already persisted this regular
            // conversation. Publish its real route only once its draft is durable.
            var wasUnpublished = _unpublishedFreshChat.TryRemove(_conversation.Id, out _);
            RefreshAttachmentStatus();
            RememberDraftCatalogue(enqueue: false);
            if (!await AwaitChatOriginalAsync(SavePendingAttachmentDraftAsync()))
            {
                RefreshAttachmentStatus(); // Keep the local imported chip and explicit draft conflict.
                return;
            }
            if (wasUnpublished) ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        }
        RefreshAttachmentStatus();
        if (added > 0)
        {
            var status = $"{added} file{(added == 1 ? "" : "s")} attached to this chat and added to File Library.";
            if (failed > 0) _scene.SetStatus(status + $" {failed} file{(failed == 1 ? "" : "s")} could not be attached.");
            else _scene.SetDiagnostic(status);
        }
    }

    private Task AddFilesLegacyFallbackAsync(IEnumerable<string> paths) => RunChatNestedOriginalAsync(() => AddFilesLegacyFallbackOriginalBodyAsync(paths));

    private async Task AddFilesLegacyFallbackOriginalBodyAsync(IEnumerable<string> paths)
    {
        var added = 0;
        var hadFailure = false;
        foreach (var path in paths)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif")
            {
                if (!_attachedImages.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    _attachedImages.Add(path);
                    _taskAttachments.AttachFiles([path]);
                    added++;
                }
                continue;
            }
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 2_000_000)
                    _attachedContext[path] = $"Attached file: {info.Name} ({info.Length:N0} bytes; content omitted because it is too large).";
                else
                    _attachedContext[path] = $"Attached file {info.Name}:\n{await AwaitChatOriginalAsync(File.ReadAllTextAsync(path, RequireChatOriginal().Token))}";
                _taskAttachments.AttachFiles([path]);
                added++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                RetainHandledOriginalChatCause(exception);
                hadFailure = true;
                SetProjectionStatus($"Could not attach {Path.GetFileName(path)}: {exception.Message}");
            }
        }
        if (added > 0)
        {
            if (!hadFailure) ShowComposerDiagnostic($"{added} file{(added == 1 ? "" : "s")} attached to this chat.");
            RefreshAttachmentStatus();
        }
    }

    private Task RefreshPersistedAttachmentPromptContextAsync() => RunChatNestedOriginalAsync(() => RefreshPersistedAttachmentPromptContextOriginalBodyAsync());

    private async Task RefreshPersistedAttachmentPromptContextOriginalBodyAsync()
    {
        if (_messageAttachments is null) return;
        _attachedImages.Clear();
        _attachedContext.Remove("persisted-attachments");
        if (_persistedAttachments.Count == 0) return;
        try
        {
            var context = await AwaitChatOriginalAsync(_messageAttachments.BuildPromptContextAsync(
                _conversation.Id,
                _persistedAttachments.Select(item => item.Id).ToArray(),
                options: null,
                RequireChatOriginal().Token));
            _attachedImages.AddRange(context.ImageBase64);
            var sections = new List<string>();
            if (!string.IsNullOrWhiteSpace(context.ExtractedText)) sections.Add(context.ExtractedText);
            if (context.Notices.Count > 0) sections.Add("Attachment processing:\n" + string.Join("\n", context.Notices));
            if (sections.Count > 0) _attachedContext["persisted-attachments"] = string.Join("\n\n", sections);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            RetainHandledOriginalChatCause(exception);
            _scene.SetStatus("Attached file context could not be loaded: " + exception.Message);
        }
    }

    public string? GetLastAssistantResponse() => _messages.LastOrDefault(message => message.Role == MessageRole.Assistant)?.Content;

    private bool MayOrganizeSavedChat(string action)
    {
        if (!_conversation.IsTemporary) return true;
        SetProjectionStatus($"Save this Temporary Chat locally before you {action}.");
        return false;
    }

    public Task TogglePinAsync() => RunChatOriginalAsync(() => TogglePinOriginalBodyAsync());

    private async Task TogglePinOriginalBodyAsync()
    {
        if (!MayOrganizeSavedChat("pin it")) return;
        _conversation = _conversation with { IsPinned = !_conversation.IsPinned, UpdatedAt = DateTimeOffset.UtcNow };
        await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(_conversation, RequireChatOriginal().Token));
        SetProjectionStatus(_conversation.IsPinned ? "Chat pinned." : "Chat unpinned.");
    }

    public Task ArchiveAsync()
    {
        if (HasSavedConversationRoute && HasStarted)
            return OrganiseCurrentSavedConversationAsync(CaptureOriginalConversationTarget(), SavedConversationOrganisationAction.Archive);
        return RunChatOriginalAsync(() =>
        {
            if (!MayOrganizeSavedChat("archive it")) return Task.CompletedTask;
            if (_messages.Count > 0)
            {
                SetProjectionStatus("The saved conversation operation owner is unavailable.");
                return Task.CompletedTask;
            }
            StartFreshConversation(); // Existing distinct fresh/draft-only behavior.
            return Task.CompletedTask;
        });
    }

    public Task DeleteConversationAsync() =>
        DeleteOriginalConversationAsync(CaptureOriginalConversationTarget(), _conversation.IsTemporary);

    private Task DeleteOriginalConversationAsync(OriginalConversationTarget target, bool temporary)
    {
        if (!IsOriginalPromptTarget(target) || _conversation.IsTemporary != temporary) return Task.CompletedTask;
        if (HasSavedConversationRoute && HasStarted)
            return OrganiseCurrentSavedConversationAsync(target, SavedConversationOrganisationAction.Delete);
        return RunChatOriginalAsync(async () =>
        {
            if (!IsOriginalPromptTarget(target) || _conversation.IsTemporary != temporary) return;
            await DeleteConversationOriginalBodyAsync();
        });
    }

    private async Task DeleteConversationOriginalBodyAsync()
    {
        var id = _conversation.Id;
        if (!_conversation.IsTemporary && _messages.Count > 0)
        {
            SetProjectionStatus("The saved conversation operation owner is unavailable.");
            return;
        }
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (_conversation.Id != id) return;
            // Discard/Delete never flushes an outgoing draft back into storage.
            _unpublishedFreshChat.TryRemove(id, out _);
            ClearOriginalComposerDraft();
            ResetToFreshConversation(_modeDefinition?.BaseMode ?? HavenMode.Chat, null, null);
            if (!_unpublishedFreshChat.ContainsKey(_conversation.Id)) _ = PersistFreshConversationAsync(_conversation);
            NotifyFreshConversationReady();
        }));
    }

    public void ShowRenameFlyout()
    {
        DemandOriginalChatCurrent();
        if (!MayOrganizeSavedChat("rename it")) return;
        var target = CaptureOriginalConversationTarget();
        _scene.ShowTextPrompt(
            "Rename chat",
            "Give this conversation a clear title.",
            _conversation.Title,
            "Rename chat",
            title => RenameOriginalConversationAsync(target, title));
    }

    public void ShowDeleteConfirmation()
    {
        DemandOriginalChatCurrent();
        var target = CaptureOriginalConversationTarget();
        var temporary = _conversation.IsTemporary;
        _scene.ShowChoicePrompt(
            temporary ? "Discard this Temporary Chat?" : "Delete this chat?",
            temporary ? "Discard the current session and its messages."
                : "This permanently deletes the saved conversation and its messages.",
            [("Delete chat", () =>
            {
                if (!IsOriginalPromptTarget(target) || _conversation.IsTemporary != temporary) return;
                _ = DeleteOriginalConversationAsync(target, temporary);
            })]);
    }

    private readonly bool _enableFreshChatTemporaryLifecycle;
    private enum FreshChatOwnership { Eligible, PublishingRegularDraft, Temporary }
    private readonly ConcurrentDictionary<Guid, FreshChatOwnership> _unpublishedFreshChat = new();

    private void TrackUnpublishedFreshChat(Conversation conversation)
    {
        RememberLocallyMintedDraftIdentity(conversation);
        if (_enableFreshChatTemporaryLifecycle && conversation.Mode == HavenMode.Chat && conversation.Kind == ConversationKind.Chat)
            _unpublishedFreshChat.TryAdd(conversation.Id, FreshChatOwnership.Eligible);
    }

    private readonly ConcurrentDictionary<Guid, byte> _startedTemporaryLifecycle = new();
    private readonly ConcurrentDictionary<Guid, byte> _temporaryAttachmentUse = new();
    private int _temporarySaveInProgress;
    private OriginalConversationTarget? _firstDraftVisit;
    private Guid? _choseRegular;
    private ConversationPresentationSnapshot? _temporaryCheckpoint;

    private bool CanStartTemporary()
    {
        if (!_enableFreshChatTemporaryLifecycle || _choseRegular == _conversation.Id || HasStarted ||
            _safetyLocked || _conversation.IsArchived || _conversation.IsTemporary ||
            _pendingAttachmentIds.Count != 0 || _scene.HasQueuedComposerMessages) return false;
        return _unpublishedFreshChat.ContainsKey(_conversation.Id) ||
            _firstDraftVisit == CaptureOriginalConversationTarget() && UsesExactOriginalDraftWrite(_conversation);
    }

    // A debounce can commit the first draft before the user reaches Options.
    // Only the exact unsent root created on this visit can be a placeholder.
    // It remains unchanged until an explicit Save replaces it by comparison.
    private async Task<ConversationPresentationSnapshot?> ObserveFirstDraftAsync(Conversation chat)
    {
        if (!CanStartTemporary() || _firstDraftVisit != CaptureOriginalConversationTarget()) return null;
        var current = await ReadOriginalPersistedChatSnapshotAsync(chat, waitForDraftWrites: true);
        var draft = current.Draft;
        var original = CaptureOriginalDraftTransition().Outgoing;
        if (current.Conversation != chat || current.Messages.Count != 0 || current.Attachments.Count != 0 ||
            current.Branches.Count != 1 || current.CurrentBranch.Reason != ConversationBranchReason.Root ||
            draft is not { QueuedMessagesJson: null, AttachmentIdsJson: "[]" } ||
            original.Target != chat || original.WriteOwner is not { } writer || !original.LocallyMinted ||
            original.Content != draft.Content || original.CatalogueReferences != draft.CatalogueReferencesJson ||
            writer.BranchId != current.CurrentBranch.Id ||
            !await AwaitChatOriginalAsync(writer.MatchesExpectedAsync(draft, RequireChatOriginal().Token))) return null;
        await DemandOriginalPersistedSnapshotCurrentAsync(current, chat);
        return current;
    }

    public Task SetTemporaryAsync(bool isTemporary) =>
        RunChatOriginalAsync(() => SetTemporaryOriginalBodyAsync(isTemporary));

    public Task ToggleTemporaryAsync() =>
        RunChatOriginalAsync(() => SetTemporaryOriginalBodyAsync(!_conversation.IsTemporary));

    private bool HasAdmittedOriginalSend()
    {
        lock (_originalSendGate) return _originalSend is { IsCompleted: false };
    }

    private async Task SetTemporaryOriginalBodyAsync(bool isTemporary)
    {
        if (_conversation.IsTemporary == isTemporary || _conversation.Mode != HavenMode.Chat ||
            _conversation.Kind != ConversationKind.Chat) return;
        if (IsSending || HasAdmittedOriginalSend() || Volatile.Read(ref _temporarySaveInProgress) != 0)
        {
            SetProjectionStatus("Wait for the current message or save to finish.");
            return;
        }
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.temporary-toggle"))) return;
        var id = _conversation.Id;
        var generation = _originalPresentationGeneration;
        if (isTemporary && _firstDraftWrite is { IsCompleted: false } saving)
            await AwaitChatOriginalAsync(saving);
        if (_conversation.Id != id || _originalPresentationGeneration != generation) return;
        var unpublished = _unpublishedFreshChat.ContainsKey(id);
        var started = HasStarted;
        var revision = Volatile.Read(ref _originalComposerRevision);
        ConversationPresentationSnapshot? checkpoint = null;
        if (isTemporary)
        {
            if (!CanStartTemporary()) return;
            await RefreshLifecycleApprovalAsync(id, generation, false);
            if (!unpublished) checkpoint = await ObserveFirstDraftAsync(_conversation);
            if (unpublished ? await AwaitChatOriginalAsync(_conversations.GetAsync(id, RequireChatOriginal().Token)) is not null :
                checkpoint is null)
            {
                SetProjectionStatus("The original draft changed. Reopen Options or start a new chat.");
                return;
            }
        }
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (_conversation.Id != id || _originalPresentationGeneration != generation || IsSending ||
                HasAdmittedOriginalSend() || Volatile.Read(ref _temporarySaveInProgress) != 0) return;
            if (isTemporary && (!CanStartTemporary() || revision != Volatile.Read(ref _originalComposerRevision) ||
                unpublished != _unpublishedFreshChat.ContainsKey(id))) return;
            if (!isTemporary && (started || _startedTemporaryLifecycle.ContainsKey(id)))
            {
                _scene.ComposerView.ReviewTemporarySave(
                    () => !_disposed && !_originalWork.IsRetiring && _conversation.IsTemporary &&
                        _conversation.Id == id && _originalPresentationGeneration == generation &&
                        Volatile.Read(ref _originalComposerRevision) == revision && !IsSending && !HasAdmittedOriginalSend(),
                    () => RunChatOriginalAsync(() => SaveTemporaryOriginalAsync(id, generation, revision)));
                return;
            }
            if (unpublished && !_unpublishedFreshChat.TryUpdate(id,
                    isTemporary ? FreshChatOwnership.Temporary : FreshChatOwnership.Eligible,
                    isTemporary ? FreshChatOwnership.Eligible : FreshChatOwnership.Temporary))
            {
                SetProjectionStatus("The ordinary draft is being saved. Start a separate new chat to use Temporary.");
                return;
            }
            _temporaryCheckpoint = checkpoint;
            if (!isTemporary) _choseRegular = id;
            _conversation = _conversation with { IsTemporary = isTemporary };
            if (OriginalDraftInputOwner.Id == id) _originalDraftInputOwner = _conversation;
            if (isTemporary) CancelFirstDraftCheckpoint();
            else ObserveDraftChange(CaptureOriginalDraftTransition().Outgoing);
            SetProjectionStatus(isTemporary ? checkpoint is null ? "Temporary chat · this session only" :
                "Temporary chat · your earlier draft remains on this device." : null);
            ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        }));
        await RefreshLifecycleApprovalAsync(id, generation, isTemporary);
    }

    private async Task RefreshLifecycleApprovalAsync(Guid id, long generation, bool temporary)
    {
        // The header and Options share this transition. The user should not
        // have to reopen Permissions to commit or see the actual choice.
        if (_conversation.Id != id || _originalPresentationGeneration != generation ||
            _conversation.IsTemporary != temporary || _scene.ComposerSource.ConversationActions is not NativeConversationOptions options)
            return;
        await options.ObserveApprovalOriginalAsync();
    }

    // Tool IDs are passive catalogue references. Files and app context
    // still require a supported, independent transfer before saving.
    private bool HasTransientFileOrApp() => _taskAttachments.Files.Count > 0 ||
        _taskAttachments.Snapshot().ExplicitAppIds.Count > 0 || _appReferences.Count > 0;

    private async Task SaveTemporaryOriginalAsync(Guid id, long generation, long revision)
    {
        if (_conversation.Id != id || _originalPresentationGeneration != generation || !_conversation.IsTemporary ||
            IsSending || HasAdmittedOriginalSend()) return;
        if (Volatile.Read(ref _contextCompactionInProgress) != 0)
        {
            SetProjectionStatus("Wait for context compaction to finish before saving this Temporary Chat.");
            return;
        }
        if (Interlocked.CompareExchange(ref _temporarySaveInProgress, 1, 0) != 0) return;
        var acknowledged = false;
        try
        {
            if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.save-temporary"))) return;
            TemporaryChatSaveRequest? request = null;
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                if (_conversation.Id != id || _originalPresentationGeneration != generation || !_conversation.IsTemporary || IsSending) return;
                if (revision != Volatile.Read(ref _originalComposerRevision))
                {
                    SetProjectionStatus("The draft changed. Review it before saving this temporary chat.");
                    return;
                }
                if (_temporaryAttachmentUse.ContainsKey(id) || _pendingAttachmentIds.Count != 0 ||
                    _persistedAttachments.Count != 0 || _attachedImages.Count != 0 ||
                    _attachedContext.Count != 0 || HasTransientFileOrApp())
                {
                    SetProjectionStatus("This chat has attachments that cannot yet be safely converted. Your Temporary Chat is unchanged.");
                    return;
                }
                if (!_messages.Any(message => message.Role == MessageRole.User))
                {
                    SetProjectionStatus("No original user message is visible to save. Restore the message and retry; this chat remains Temporary.");
                    return;
                }
                if (OriginalDraftInputOwner.Id != id)
                {
                    SetProjectionStatus("Return to this chat's own draft before retrying Save.");
                    return;
                }
                var checkpoint = _temporaryCheckpoint;
                var pending = CaptureOriginalDraftTransition().Outgoing;
                if (pending.Content != _composerInput.Text ||
                    !ChatDraftCatalogue.MatchesDraft(pending.CatalogueReferences, pending.Content, []))
                {
                    SetProjectionStatus("Check the items in your draft before saving. This chat is still temporary.");
                    return;
                }
                request = new(_conversation, _messages.ToArray(), pending.Content, [],
                    checkpoint?.Conversation, checkpoint?.Draft, checkpoint?.CurrentBranch.Id)
                {
                    DraftCatalogueReferences = pending.CatalogueReferences,
                    Compactions = CurrentTemporaryCompactions().ToArray()
                };
                SetProjectionStatus("Saving this Temporary Chat locally…");
            }));
            if (request is null) return;
            if (_conversations is not ITemporaryChatSaveRepository owner)
            {
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
                    SetProjectionStatus("Atomic local save is unavailable. This chat remains Temporary.")));
                return;
            }
            if (request.Compactions.Count > 0 && !owner.SupportsCompactionSummaries)
            {
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
                    SetProjectionStatus("This local store cannot save the retained summaries atomically. Your Temporary Chat and its full history are unchanged.")));
                return;
            }
            var receipt = await AwaitChatOriginalAsync(owner.SaveTemporaryChatAsync(request, RequireChatOriginal().Token));
            acknowledged = true;
            if (receipt.BranchId == Guid.Empty ||
                receipt.Conversation != (request.Original with { IsTemporary = false, UpdatedAt = receipt.Conversation.UpdatedAt }) ||
                !receipt.CompactionSummaryIds.Order().SequenceEqual(request.Compactions.Select(compaction => compaction.Summary.Id).Order()))
                throw new InvalidOperationException("The save receipt does not match the confirmed chat.");
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                if (_conversation.Id != id || _originalPresentationGeneration != generation) return;
                _conversation = receipt.Conversation;
                _temporaryCheckpoint = null;
                _choseRegular = id;
                _temporaryCompactions.Remove(id);
                _unpublishedFreshChat.TryRemove(id, out _);
                RememberOriginalDraftBranch(id, receipt.BranchId);
                // The temporary conversion transaction issued this exact saved
                // row with its own timestamp; do not adopt another view's later value.
                RememberOriginalDraftWriteOwner(receipt.Conversation, receipt.BranchId,
                    request.DraftText.Length == 0 && request.DraftCatalogueReferences is null ? null :
                        new ConversationDraft(id, receipt.BranchId, request.DraftText, "[]", receipt.Conversation.UpdatedAt)
                        { CatalogueReferencesJson = request.DraftCatalogueReferences });
                if (OriginalDraftInputOwner.Id == id)
                {
                    _originalDraftInputOwner = receipt.Conversation;
                    var latestDraft = _composerInput.Text;
                    var latest = CaptureOriginalDraftMutation(_conversation, latestDraft, _pendingAttachmentIds);
                    if (latestDraft != request.DraftText || latest.CatalogueReferences != request.DraftCatalogueReferences)
                        _ = EnqueueOriginalDraftMutationAsync(latest);
                }
                // The writer has now issued the branch. Rebuild from the
                // saved owner so history, actions and progress share its scope.
                RefreshMessages();
                SetProjectionStatus("This chat is saved locally.");
                ConversationStateChanged?.Invoke(this, EventArgs.Empty);
            }));
            await RefreshLifecycleApprovalAsync(id, generation, false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or System.Data.Common.DbException)
        {
            RetainHandledOriginalChatCause(exception);
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() => SetProjectionStatus(acknowledged
                ? "Local storage acknowledged Save, but the view could not refresh. Reopen the chat to see its actual saved state."
                : "Local save could not be completed. This chat remains Temporary; choose Save again to retry.")));
        }
        finally { Volatile.Write(ref _temporarySaveInProgress, 0); }
    }

    private Task<bool> EnsureConversationMayActAsync(string operation) => RunChatNestedOriginalAsync(() => EnsureConversationMayActOriginalBodyAsync(operation));

    private async Task<bool> EnsureConversationMayActOriginalBodyAsync(string operation)
    {
        if (Volatile.Read(ref _originalDraftDetachInFlight) != 0 && operation is "chat.send" or "chat.regenerate")
        {
            SetProjectionStatus("Wait for the pending attachment change to finish.");
            return false;
        }
        if (Volatile.Read(ref _temporarySaveInProgress) != 0 && operation != "chat.save-temporary")
        {
            SetProjectionStatus("Wait for the current local save to finish.");
            return false;
        }
        try
        {
            await AwaitChatOriginalAsync(_safety.EnsureMayActAsync(_conversation.Id, operation, RequireChatOriginal().Token));
            return true;
        }
        catch (ConversationSafetyLockException originalCaughtCause)
        {
            RetainHandledOriginalChatCause(originalCaughtCause);
            await AwaitChatOriginalAsync(RefreshSafetyStateAsync());
            return false;
        }
    }

    private Task RefreshSafetyStateAsync() => RunChatNestedOriginalAsync(() => RefreshSafetyStateOriginalBodyAsync());

    private async Task RefreshSafetyStateOriginalBodyAsync()
    {
        var original = RequireChatOriginal();
        var snapshot = await AwaitChatOriginalAsync(_safety.GetSnapshotAsync(_conversation.Id, original.Token));
        // Send cleanup can arrive on a provider continuation. The row actions invalidate
        // the native scene synchronously, so join this actual owner's UI publication.
        var publication = Scene.Dispatcher.InvokeAsync(() => original.RunAcceptedPublicationCallback(() =>
        {
            _safetyLocked = snapshot.State == ConversationSafetyState.Locked;
            _scene.SetSafetyLocked(_safetyLocked);
            // The safety lock is ONE dimension of the send gate. Reassert the model-availability
            // dimension immediately: SetSafetyLocked's draft-text rule must never re-enable Send
            // while the selected model is not positively available.
            PublishOriginalModelGateVisual();
            if (_safetyLocked)
                SetProjectionStatus("This conversation is safety-locked after three confirmed safety flags. Sending, editing, branching and regeneration are disabled; deletion remains available.");
        })).GetTask();
        await original.AwaitAsync(publication).ConfigureAwait(false);
    }

    private void WireScene()
    {
        _bus.RegisterElement("Chat.Composer.Add", Scene);
        _bus.RegisterElement("Chat.Composer.Instruction", Scene);
        _bus.RegisterElement("Chat.Composer.Send", Scene);
        _bus.RegisterElement("Chat.Problems.Resolve", Scene);

        // Dual is now a Plugin-owned capability, not a first-party composer bar. Do not
        // auto-inject the Dual control from NewChatPage; explicit Plugin activation owns it.
        _dual = null;

        _scene.SendRequested += (_, _) => _ = SubmitCurrentInstructionAsync();
        _scene.BindHeaderActions(
            context => !_disposed && !_originalWork.IsRetiring && Equals(context, CaptureOriginalConversationTarget()));
        // The shared composer's direct send path returns the SAME admitted send task the page runs,
        // instead of discarding SubmitCurrentInstructionAsync through the legacy event.
        _scene.ComposerDirectSend = _ => new ValueTask(SubmitCurrentInstructionAsync());
        _scene.ComposerSource.TaskActions = new NativeTaskComposerActions(this);
        _scene.ComposerSource.OrdinaryQueue = new OrdinaryFollowUps(this);
        _scene.ComposerSource.HasOrdinarySteer = CanOfferSteering;
        _scene.ComposerSource.CanOrdinarySteer = CanSendSteering;
        _scene.ComposerSource.SteerOrdinary = SteerOrdinaryAsync;
        _scene.ComposerSource.DraftAwaitingSteer = SameSteeringDraft;
        _scene.ComposerSource.ActionContextIdentity = CaptureOriginalComposerActionIdentity;
        _scene.ComposerSource.ConversationActions = new NativeConversationOptions(this);
        _scene.ConfigureAttachQueryOwner(() => !_disposed && !_originalWork.IsRetiring);
        _scene.AttachQueryStarted += (_, _) => _activeMention = null;
        _scene.BindScopedTaskSummary(ReadCurrentConversationTaskSummary);
        _scene.StopRequested += OnStopRequested;
        _composerInput.Invalidated += OnComposerEditCompleted;
        _composerInput.FocusLeft += CheckpointFirstDraft;
        _scene.ResolveProblemsRequested += (_, _) =>
        {
            if (_originalWork.IsRetiring) return;
            _bus.Fire("Chat.Problems.Resolve.Click");
            ShowResolveProblems();
        };
        _scene.ManageLocalModelsRequested += (_, _) =>
        {
            if (_originalWork.IsRetiring) return;
            // The recovery action only requests the shared Home local-model management route; it
            // never fabricates a model or changes the send gate.
            RequestManageLocalModels();
        };
        _scene.RetryResponseRequested += (_, _) =>
        {
            if (_originalWork.IsRetiring) return;
            _bus.Fire("Chat.Response.Retry.Click");
            _ = RetryFailedResponseAsync();
        };
        _scene.LinkLocalChatsRequested += (_, _) =>
        {
            if (!_originalWork.IsRetiring && _responseFailure is { ReviewStorage: true } failure)
                _ = RunChatOriginalAsync(() => LinkLocalChatsAsync(failure));
        };
        _scene.ChangeModelRequested += (_, _) =>
        {
            if (_originalWork.IsRetiring) return;
            _bus.Fire("Chat.Response.ChangeModel.Click");
            RequestChangeModel();
        };
        _scene.AddActionSelected += (_, action) =>
        {
            if (_originalWork.IsRetiring) return;
            // The page owns the picker for every host. Other commands still
            // travel to the host's own menu dispatch.
            if (action == AddMenu.AddMenuAction.File)
            {
                _ = AddFileAsync();
                return;
            }
            if (_activeMention is not null) ConsumeActiveMention();
            AddActionSelected?.Invoke(this, action);
        };
        _scene.AssistantCatalogueRequested += (_, _) =>
        {
            if (!_originalWork.IsRetiring) AssistantCatalogueRequested?.Invoke(this, EventArgs.Empty);
        };
        _scene.CatalogItemSelected += (_, selection) =>
        {
            if (_originalWork.IsRetiring) return;
            // Settings use the same canonical selection owner, but do not accept or
            // replace a pending catalogue mention in the retained message draft.
            var appliesCatalogueSelection = selection.Kind is not
                (AddMenu.AddMenuAction.AllowActions or AddMenu.AddMenuAction.VisualResponses);
            if (appliesCatalogueSelection && _activeMention is not null)
                ConsumeActiveMention();
            ApplyAddSelection(selection);
            _scene.AcknowledgeAttachQuerySelection(selection);
            AddCatalogItemSelected?.Invoke(this, selection);
            if (appliesCatalogueSelection) FocusComposer();
        };
        _scene.MessageActionRequested += OnMessageActionRequested;
        _scene.MarkdownCodeActionRequested += OnMarkdownCodeActionRequested;
        _scene.ComposerView.Bindings.RemoveContext = entryId =>
            _contextReadout?.Target == CaptureOriginalConversationTarget() ? RemoveContextEntryAsync(entryId) : Task.CompletedTask;
        _scene.ComposerView.Bindings.ContextOpened = RefreshVisibleContextWindow;
        _scene.AttachmentRemoveRequested += OnAttachmentRemoveRequested;
        Scene.InputSubmitted += OnInputSubmitted;
        Scene.PointerPressedOutside += OnOriginalPointerPressedOutside;
    }

    private Task InitialiseAsync() => RunChatNestedOriginalAsync(() => InitialiseOriginalBodyAsync());

    private async Task InitialiseOriginalBodyAsync()
    {
        // Join the shared composer's guarded initialization before the page's first
        // conversation target is published/restored, so the composer is never presented as a
        // ready empty mount before its real input is wired.
        await AwaitChatOriginalAsync(_scene.ComposerInitialization);
        await AwaitChatOriginalAsync(_scene.HeaderInitialization);
        await AwaitChatOriginalAsync(_inlinePermissionCard.InitializeAsync(RequireChatOriginal().Token));
        await AwaitChatOriginalAsync(SetStatusAsync("Checking available models…"));
        await AwaitChatOriginalAsync(RefreshModelsAsync());
    }

    private void OnStopRequested(object? sender, EventArgs e) => RunOriginalChatNotification(() => OnStopRequestedOriginalBody(sender, e));

    private void OnStopRequestedOriginalBody(object? sender, EventArgs e)
    {
        if (_originalWork.IsRetiring) return;
        TryStopResponse();
    }

    private void OnInputSubmitted(Input input) => RunOriginalChatNotification(() => OnInputSubmittedOriginalBody(input));

    private void OnInputSubmittedOriginalBody(Input input)
    {
        if (_originalWork.IsRetiring) return;
        foreach (var surface in _generatedSurfaces.Values)
        {
            if (!surface.OwnsInput(input)) continue;
            _ = RunChatOriginalAsync(() => surface.SubmitInputAsync(input));
            return;
        }
    }

    private void OnComposerEditCompleted(object? sender, EventArgs e)
    {
        // Every real TEXT change is the canonical draft trigger for THIS conversation.
        // Instruction invalidation is NOT an edit signal: the SAME element also raises it for
        // caret, focus, state and motion updates, so a caret move over the send's own
        // programmatic clear must never be mistaken for a user deletion. The
        // revision/target/snapshot are captured OUTSIDE the notification original, so the raw
        // draft write never inherits a presentation publication demand; restore/clear
        // publications are recorded as observed text rather than saved.
        var text = _composerInput.Text ?? string.Empty;
        var caret = _composerInput.CaretIndex;
        OriginalDraftMutation? observedMutation = null;
        lock (_originalDraftGate)
        {
            if (_suppressOriginalDraftSave)
            {
                _originalComposerText = text;
            }
            else if (!string.Equals(text, _originalComposerText, StringComparison.Ordinal))
            {
                // TextChanging is synchronous, just before the native caret move.
                // When the old prefix and suffix both match an insertion at the
                // old caret, the new token includes every inserted character.
                var prior = _originalComposerText ?? string.Empty;
                var inserted = text.Length - prior.Length;
                if (inserted > 0 && caret >= 0 && caret <= prior.Length &&
                    prior.AsSpan(0, caret).SequenceEqual(text.AsSpan(0, caret)) &&
                    prior.AsSpan(caret).SequenceEqual(text.AsSpan(caret + inserted)))
                    caret += inserted;
                _originalComposerText = text;
                if (!_originalWork.IsRetiring)
                {
                    Interlocked.Increment(ref _originalComposerRevision);
                    // Queue transfers publish their own acknowledged clear.
                    // Ordinary edits never concatenate or discard pending items.
                    RecordInlineEdit(OriginalDraftInputOwner, prior, text);
                    observedMutation = CaptureOriginalDraftMutation(OriginalDraftInputOwner, text, _pendingAttachmentIds);
                }
            }
        }
        // Metadata is serialized above; no actual draft/source callback runs beneath it.
        if (observedMutation is not null)
        {
            _scene.ComposerView.Bindings.WithdrawDocument();
            ObserveDraftChange(observedMutation);
        }
        RunOriginalChatNotification(() => OnComposerEditCompletedOriginalBody(caret));
    }

    private void OnComposerEditCompletedOriginalBody(int caret)
    {
        if (_originalWork.IsRetiring) return;
        if (_scene.HandleAttachQueryInput()) { _activeMention = null; return; }
        if (ChatMentionQueryParser.TryParse(_composerInput.Text, caret, out var mention))
        {
            _activeMention = mention;
            _scene.ShowMentionSearch(mention.Query);
            return;
        }

        if (_activeMention is null) return;
        _activeMention = null;
        _scene.HideAddMenu();
    }

    private void ConsumeActiveMention()
    {
        if (_activeMention is not { } mention) return;
        _activeMention = null;
        var text = _composerInput.Text;
        if (mention.Start < 0 || mention.Length <= 0 || mention.Start + mention.Length > text.Length) return;
        if (text[mention.Start] != '@' ||
            !text.AsSpan(mention.Start + 1, mention.Length - 1).SequenceEqual(mention.Query.AsSpan())) return;
        _composerInput.Text = text.Remove(mention.Start, mention.Length);
        _composerInput.SetSelection(mention.Start, mention.Start);
    }

    private void ShowResolveProblems()
    {
        _scene.ShowResolveProblemsMenu(
            "Resolve Problems",
            "Choose what is going wrong. 9to1 will apply the selected recovery directly.",
            [
                ("Hallucinating", () => SetRecoveryDraft("Stop and audit your previous responses in this chat for hallucinations. Re-check every factual claim against the information actually available, clearly separate verified facts from assumptions, correct anything unsupported, and ask for missing information instead of guessing.")),
                ("Looping", () => SetRecoveryDraft("You are repeating the same approach. Stop the loop, briefly identify what has already been attempted and why it did not work, then choose a materially different approach and continue from there without repeating earlier steps.")),
                ("Recurring Bug in Produced Code", () => SetRecoveryDraft("The produced code has a recurring bug. Reproduce or trace the failure, compare it with the previous attempted fixes, identify the underlying root cause, then propose the smallest complete correction and explain how to verify that the same bug no longer recurs. Do not repeat an earlier patch unchanged.")),
                ("Something Else", () => SetRecoveryDraft("Review this conversation for the unresolved problem. Summarise the observed symptoms and attempted fixes, identify the most likely root cause, state what evidence is still missing, and propose the safest next step without claiming success until it is verified."))
            ]);
    }

    internal Task SubmitOverlayInstructionAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        SetRecoveryDraft(text.Trim());
        return Task.CompletedTask;
    }
    private void SetRecoveryDraft(string text)
    {
        if (_conversation.Mode == HavenMode.Tasks)
        {
            SetProjectionStatus("Same-task recovery is unavailable until the original Task/Run owner supplies a safe recovery operation. The current run was not stopped or restarted.");
            return;
        }
        if (_isSending)
        {
            _pendingInstruction = text;
            _pendingInstructionPreservesDraft = true;
            SetProjectionStatus("Stopping the current response and applying the recovery…");
            _sendCancellation?.Cancel();
            return;
        }

        var preservedDraft = _composerInput.Text;
        if (!CanUseSelectedModel)
        {
            _pendingInstruction = text;
            _pendingInstructionPreservesDraft = true;
            SetModelGateStatus("Checking model availability…");
            return;
        }
        SetDraft(text);
        _ = SubmitCurrentInstructionAsync();
        SetDraft(preservedDraft);
    }

    private Task SubmitCurrentInstructionAsync() => AdmitOriginalSendAsync();

    private async Task SubmitCurrentInstructionOriginalBodyAsync(Conversation originalConversation, long originalGeneration, string originalInstruction,
        OriginalResponseRegeneration? regeneration = null, ModelOutcome? outcome = null)
    {
        // Send and the first autosave cannot both claim the unsaved root.
        if (_firstDraftWrite is { IsCompleted: false } checkpoint)
            await AwaitChatOriginalAsync(checkpoint);
        var instruction = originalInstruction;
        var originalOptions = CurrentHostedOptions();
        // Classify once against the admitted input and tool selection. Only
        // a real handoff needs to capture the original composer.
        var translation = originalConversation.SpaceId == SpaceRegistry.TranslateSpaceId;
        var wantsTask = !translation && (outcome?.StartsTask() == true || GoalExecutionSemantics.IsGoalPrompt(instruction));
        var routeToTask = !translation && regeneration is null && originalConversation.Mode == HavenMode.Chat &&
            !originalConversation.IsTemporary && (wantsTask || (outcome is null &&
            // A selected native Chat tool belongs to the original interactive
            // branch. "Run" or "build" alone must not move it to a Task that
            // cannot inherit its permission or continue a native question.
            !_taskAttachments.Capabilities.Any(item => item.Key is "web-search" or "current-time" or
                "tool-register" or "dulche-sandbox" or "blitz-surface" or "dulche-ritz") &&
            SpacesChatIntentRouting.ShouldRouteToCanonicalTask(instruction, EffectiveChatActionMode, false)));
        var taskOrigin = routeToTask && originalConversation.Kind == ConversationKind.Chat
            ? CaptureChatTaskOrigin(originalConversation, originalGeneration, instruction, outcome, originalOptions) : null;
        if (_chatOptionsOwner is { } optionsOwner && UsesSharedPersistedChatSnapshot(originalConversation))
        {
            var inputRevision = Volatile.Read(ref _originalComposerRevision);
            var before = originalOptions;
            var problem = await AwaitChatOriginalAsync(HostedOptionsPort.AttemptAsync(async () =>
            {
                // A regeneration can create a new branch without reloading the page.
                // Adopt only that exact branch and retire all session overrides.
                if (regeneration is not null && before?.Branch.Id != regeneration.BranchId)
                {
                    var snapshot = await ReadOriginalPersistedChatSnapshotAsync(originalConversation, waitForDraftWrites: true);
                    if (snapshot.CurrentBranch.Id != regeneration.BranchId)
                        throw new ConversationComposerOptionsConflictException();
                    await DemandOriginalPersistedSnapshotCurrentAsync(snapshot, originalConversation);
                    DemandOriginalChatPublication();
                    if (!ReferenceEquals(before, CurrentHostedOptions()))
                        throw new ConversationComposerOptionsConflictException();
                    RestoreHostedOptions(snapshot);
                    originalOptions = CurrentHostedOptions() ?? throw new ConversationComposerOptionsConflictException();
                }
                if (originalOptions is { } observed)
                    await optionsOwner.DemandCurrentAsync(observed, RequireChatOriginal().Token);
                else if (_chatOptions?.Conversation.Id == originalConversation.Id)
                    throw new ConversationComposerOptionsConflictException();
            }));
            if (_conversation.Id != originalConversation.Id || _originalPresentationGeneration != originalGeneration) return;
            if (problem is not null || !ReferenceEquals(originalOptions, CurrentHostedOptions()) ||
                regeneration is null && (Volatile.Read(ref _originalComposerRevision) != inputRevision ||
                    !string.Equals(_composerInput.Text.Trim(), instruction, StringComparison.Ordinal)))
            {
                SetProjectionStatus(problem ?? "The chat changed. Check the draft and options before sending.");
                return;
            }
        }
        // Snapshot the choice at admission. A new task has its own durable
        // identity. A temporary chat or a Just Chat restriction must never
        // become a persisted tool-using task through this shortcut.
        var startsNewTask = false;
        var translationTargets = translation
            ? regeneration?.TranslationTargets ?? _scene.ComposerSource.Translation?.Snapshot() : null;
        if (translation && _dual is { IsActive: true })
        {
            SetProjectionStatus("Leave model comparison to translate into the selected languages.");
            return;
        }
        if (PlanOnly && (originalConversation.Mode == HavenMode.Tasks || wantsTask))
        {
            SetProjectionStatus("Plan only needs a response. Choose a response level or remove Plan only before starting a task.");
            return;
        }
        if (regeneration is null && originalConversation.Mode == HavenMode.Chat && wantsTask &&
            (originalConversation.IsTemporary || EffectiveChatActionMode == ChatActionMode.JustChat || _dual is { IsActive: true }))
        {
            SetProjectionStatus(originalConversation.IsTemporary
                ? "Use a saved chat for tasks, or choose a response on the model slider."
                : "Choose a response on the model slider, or leave comparison and Just Chat to start a task.");
            return;
        }
        if (routeToTask)
        {
            if (originalConversation.Kind == ConversationKind.Chat)
            {
                // The Chat owns these files. Current draft evidence cannot
                // transfer its rows or extracted content to a different Task.
                bool KeepFilesInChat()
                {
                    if (_pendingAttachmentIds.Count == 0 && _persistedAttachments.Count == 0 &&
                        !_attachedContext.ContainsKey("persisted-attachments") &&
                        (_messageAttachments is null || _attachedImages.Count == 0)) return false;
                    SetProjectionStatus("These files belong to this chat. Keep working here, or start a task separately and add the files there.");
                    return true;
                }

                if (KeepFilesInChat()) return;
                if (taskOrigin is null || !taskOrigin.IsCurrent())
                {
                    SetProjectionStatus(!CanUseSelectedModel ? "Choose an available model before starting a task." :
                        "Reopen this chat in Spaces before starting a task. Your draft is still here.");
                    return;
                }
                if (taskOrigin.VerifySaved is { } verify)
                {
                    var refusal = await AwaitChatOriginalAsync(HostedOptionsPort.AttemptAsync(
                        () => verify(RequireChatOriginal().Token)));
                    if (_conversation.Id != originalConversation.Id || _originalPresentationGeneration != originalGeneration) return;
                    DemandOriginalChatPublication();
                    if (KeepFilesInChat()) return;
                    if (refusal is not null || !taskOrigin.IsCurrent())
                    {
                        SetProjectionStatus(refusal ?? "The chat changed. Check your draft before starting a task.");
                        return;
                    }
                }
            }
            var routedNow = DateTimeOffset.UtcNow;
            var routedTaskConversation = new Conversation(
                Guid.NewGuid(),
                HavenMode.Tasks,
                ConversationKind.Task,
                "New task",
                null,
                null,
                false,
                false,
                routedNow,
                routedNow,
                SpaceId: _conversation.SpaceId);
            startsNewTask = true;
            _conversation = routedTaskConversation;
            originalConversation = routedTaskConversation;
            _originalDraftInputOwner = null;
            _originalPresentationGeneration++;
            originalGeneration = _originalPresentationGeneration;
        }
        RequireChatOriginal().AllowsSourceContextTransition = false;
        RequireChatOriginal().BindPublicationGuard(() => _conversation.Id == originalConversation.Id && _originalPresentationGeneration == originalGeneration);
        DemandOriginalChatPublication();
        if (_isSending || Volatile.Read(ref _temporarySaveInProgress) != 0 || string.IsNullOrWhiteSpace(instruction)) return;
        if (CanonicalPermissionWaiting is { } pausedPermission)
        {
            SetProjectionStatus(FormatCanonicalPermissionObservation(pausedPermission));
            DemandOriginalChatPublication();
            return; // No Cancel/new Send or provider callback is a same-run continuation.
        }
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.send"))) return;
        var discussion = originalConversation.Mode == HavenMode.Tasks && IsFinishedTaskDiscussion;
        if (discussion)
        {
            // A conversation turn uses the same saved history and a newly
            // admitted model. Never feed completed input to the initial Task owner.
            if (!await AwaitChatOriginalAsync(_sessions.CanDiscussFinishedTaskAsync(originalConversation, RequireChatOriginal().Token)))
            {
                _finishedTaskDiscussion = null;
                SetProjectionStatus("Check the task status before sending. Your draft is saved.");
                return;
            }
            if (SpacesChatIntentRouting.IsExplicitGoal(instruction))
            {
                SetProjectionStatus("Start a new task in Agent for a new goal. Your draft is saved.");
                return;
            }
        }
        if (regeneration is null && !CanUseSelectedModel)
        {
            // A refused composer send stays an editable draft. A later catalogue
            // refresh or different model selection must not replay it.
            if (!_pendingInstructionPreservesDraft) _pendingInstruction = null;
            SetModelGateStatus("Checking availability. Send again when a model is ready.");
            return;
        }
        // Exact admitted model snapshot: a held retry or a later degraded refresh must not
        // swap the admitted model mid-send across awaits.
        var admittedModel = regeneration?.Model ?? _selectedModel!;
        if (WorkContext is { } readContext && !WorkContextDetached)
        {
            if (admittedModel.ProviderIdentity is null || _dual is { IsActive: true })
            {
                SetProjectionStatus("Choose one active model for this document.");
                return;
            }
            try
            {
                var fresh = await AwaitChatOriginalAsync(readContext(RequireChatOriginal().Token));
                if (WorkContextDetached || WorkContext != readContext || _isSending) return;
                _appReferences.RemoveAll(reference => reference.TabId == fresh.TabId);
                _appReferences.Add(fresh);
                RefreshAttachmentStatus();
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            {
                SetProjectionStatus("The document changed or closed. Check your attachment before sending.");
                return;
            }
        }

        if (regeneration is null && _acceptedPersistedContextNeedsRefresh)
        {
            await AwaitChatOriginalAsync(RefreshPersistedAttachmentPromptContextAsync());
            _acceptedPersistedContextNeedsRefresh = false;
        }

#if !ANDROID
        if (regeneration is null && _appReferences.Count > 0)
        {
            string? notice = null;
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                DemandOriginalChatPublication();
                notice = WorkInteractionNotice(admittedModel);
                if (notice != null) SetProjectionStatus(notice);
            }));
            if (notice != null) return;
        }
#endif
        ReviewedDocumentTurn? documentTurn = null;
        var documentSections = regeneration?.AttachmentContext ?? _attachedContext.Values.ToArray();
        if (admittedModel.ProviderIdentity is not { IsLocal: true } &&
            (_appReferences.Count > 0 || documentSections.Count > 0))
        {
            documentTurn = await ReviewDocumentAsync(admittedModel, instruction, documentSections, regeneration);
            if (documentTurn is null) return;
        }

        if (_dual is { IsActive: true })
        {
            if (regeneration is not null)
            {
                SetProjectionStatus("Turn off comparison before regenerating a saved response.");
                return;
            }
            if (originalConversation.IsTemporary)
            {
                SetProjectionStatus("Temporary Chat comparison is unavailable. Turn off comparison to send privately.");
                return;
            }
            if (originalConversation.Mode == HavenMode.Tasks)
            {
                SetProjectionStatus("Canonical Tasks dual comparison is unavailable. Choose one configured task provider.");
                DemandOriginalChatPublication();
                return; // No canonical or dual provider/controller invocation was admitted.
            }
            if (!_dual.CanRun)
            {
                SetProjectionStatus(_dual.SecondModelKey is null
                    ? "Choose Model B beside the composer before sending in dual mode."
                    : "A dual comparison is already running.");
                return;
            }
            await AwaitChatOriginalAsync(RunDualComparisonAsync(instruction, admittedModel));
            return;
        }

        CancellationTokenSource? originalSendCancellation = null;
        var advanceQueue = false;
        NewChatOriginalInitialTaskObservation? initialTaskObservation = null;
        // The GENUINELY COMMITTED canonical user message. The real owning session acknowledges
        // this only after its actual conversation write and user-message write both succeeded;
        // the earlier UserMessage stream event is presentation-only and is never acceptance.
        ChatMessage? admittedUser = regeneration?.UserInput;
        Guid? acceptedBranch = regeneration?.BranchId;
        bool replyFinished = false;
        Guid? committedUserMessageId = regeneration?.UserInput.Id;
        var titleFirst = _messages.Count == 0 && originalConversation.Title == "New chat" &&
            originalConversation.CreatedAt == originalConversation.UpdatedAt;
        var sendRevision = Volatile.Read(ref _originalComposerRevision);
        var draftOwner = OriginalDraftInputOwner;
        // The exact canonical draft identity this send consumes, captured BEFORE its own clear.
        // Both the accepted retirement and the attachment association use THIS snapshot, so a
        // newer draft typed or attached while the response streams is never retired or
        // mis-associated with an older user message.
        var acceptedSend = regeneration is null
            ? CaptureOriginalAcceptedSend(draftOwner, sendRevision, _composerInput.Text, _pendingAttachmentIds,
                fencePersistedInput: UsesSharedPersistedChatSnapshot(originalConversation) &&
                    _conversations is IConversationAdmittedChatInputRepository && _sessions.SupportsPersistedChatInputAdmission)
            : null; // Regeneration reuses persisted input and never consumes the composer draft.
        // Freeze selections with this draft. An attachment is relevance only. The
        // action ceiling, current catalogue and runtime permissions still apply.
        var availableForSend = ActiveCapabilitiesForCurrentChat();
        var selectedForSend = regeneration is null
            ? _taskAttachments.Capabilities.Select(ActiveCapability.FromDefinition).Intersect(availableForSend).ToArray()
            : Array.Empty<ActiveCapability>();
        PersistedChatInputIntent? admittedPersistedInput = null;
        FirstChatInput? firstChatInput = null;
        ChatInlineInput? inlineForSend = null;
        string? persistedInputRefusal = null;
        IReadOnlyList<string>? exactImages = null;
        string? exactRegisteredContext = null;
        GenerationOptions? exactGenerationOptions = null;
        bool exactPayloadChanged = false;
        OriginalQuestionSendRegistration? questionRegistration = null;
        async Task OnInputCommittedAsync(ChatMessage committedInput, PersistedChatInputReceipt? exact = null)
        {
            if (acceptedSend is null)
                throw new InvalidOperationException("Regeneration must reuse its original input without committing a new user message.");
            // This is the actual storage owner's acknowledgement, never the earlier
            // presentation event. Set the durable identity before any UI/source cleanup.
            committedUserMessageId = committedInput.Id;
            admittedUser = committedInput;
            acceptedBranch = exact?.BranchId;
            var becameDurable = firstChatInput is null
                ? _unpublishedFreshChat.TryRemove(committedInput.ConversationId, out _)
                : BindCommittedFirstChat(acceptedSend, firstChatInput,
                    exact ?? throw new InvalidOperationException("The first message has no storage receipt."));
            _startedTemporaryLifecycle.TryAdd(committedInput.ConversationId, 0);
            if (exact is not null)
                await AcknowledgeOriginalPersistedInputAttachmentsAsync(acceptedSend, exact);
            await RetireCommittedSendDraftAsync(acceptedSend);
            var titled = titleFirst && firstChatInput is null && exact is not null &&
                exact.Conversation.Title == PersistedChatInputIntent.InitialTitle(committedInput.Content, ChatInlineInput.Read(committedInput));
            if (becameDurable || titled || inlineForSend is not null)
            {
                var owner = RequireChatOriginal();
                await owner.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    owner.RunAcceptedPublicationCallback(() =>
                    {
                        if (firstChatInput is not null && exact is not null)
                            PublishCommittedFirstChat(acceptedSend, firstChatInput, exact);
                        else if (titled && exact is not null && _conversation == acceptedSend.Target &&
                        _originalPresentationGeneration == originalGeneration && acceptedSend.Consumed.ResolvedBranchId == exact.BranchId)
                    {
                        lock (_originalDraftGate)
                        {
                            _conversation = exact.Conversation;
                            if (_originalDraftInputOwner?.Id == _conversation.Id) _originalDraftInputOwner = _conversation;
                        }
                        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
                    }
                    else if (becameDurable && _conversation.Id == committedInput.ConversationId)
                            ConversationStateChanged?.Invoke(this, EventArgs.Empty);
                        if (inlineForSend is not null) RetireTurnSelections(acceptedSend, inlineForSend);
                    })).GetTask());
            }
            if (exact is not null) questionRegistration?.RecordCommitted(exact);
        }
        if (originalConversation.IsTemporary && (_appReferences.Count != 0 || _attachedImages.Count != 0 || _attachedContext.Count != 0 ||
            _pendingAttachmentIds.Count != 0 || HasTransientFileOrApp()))
            _temporaryAttachmentUse.TryAdd(originalConversation.Id, 0);
        void RestoreUnsentOriginalInstructionIfUnchanged()
        {
            // A refused/aborted admission must not lose the text, but newer typing wins — and the
            // composer must still belong to the conversation that sent it: after a real
            // transition the unsent text stays durable in ITS OWN canonical draft instead of
            // being published into a different conversation's composer.
            if (acceptedSend is null) return;
            if (Volatile.Read(ref _originalComposerRevision) != sendRevision) return;
            if (OriginalDraftInputOwner.Id != acceptedSend.Target.Id) return;
            var restored = acceptedSend.Consumed.Content;
            RestoreUnsentOriginalInstruction(string.IsNullOrEmpty(restored) ? instruction : restored);
            RestoreInlineAfterRefusal(acceptedSend);
        }
        // The restore reads and writes the live composer control, so it must run on the UI
        // thread even though the send body executes on the original background context.
        async Task RestoreUnsentOriginalInstructionIfUnchangedUiAsync()
        {
            if (acceptedSend?.InputFence is null)
            {
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(RestoreUnsentOriginalInstructionIfUnchanged));
                return;
            }
            // Exact unaccepted input must survive an already-requested close even
            // when the retired TextBox can no longer publish. Update only the
            // SAME unchanged original's durable-composer mirror; final departure
            // joins this Send before it captures the mirror. A newer local edit
            // or another owner/branch is never replaced.
            var restored = string.IsNullOrEmpty(acceptedSend.Consumed.Content) ? originalInstruction : acceptedSend.Consumed.Content;
            bool StillOwnsUnchangedInput() =>
                Volatile.Read(ref _originalComposerRevision) == sendRevision &&
                OriginalDraftInputOwner.Id == acceptedSend.Target.Id &&
                _originalDraftBranches.GetValueOrDefault(acceptedSend.Target.Id) ==
                    (acceptedSend.Consumed.ResolvedBranchId ?? Guid.Empty);
            lock (_originalDraftGate)
                if (StillOwnsUnchangedInput() && string.IsNullOrEmpty(_originalComposerText))
                    _originalComposerText = restored;
            var original = RequireChatOriginal();
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                original.RunAcceptedPublicationCallback(() =>
                {
                    bool current;
                    lock (_originalDraftGate) current = StillOwnsUnchangedInput();
                    if (!current) return;
                    RestoreUnsentOriginalInstruction(restored);
                    RestoreInlineAfterRefusal(acceptedSend);
                })).GetTask());
        }
        // Only before stream acquisition or after a cleanly joined stream.
        // The actual receipt wins over cancellation, including cancellation
        // during the separate first-turn read before the user bubble appears.
        async Task FinishEarlyFirstChatStopAsync()
        {
            if (committedUserMessageId is null)
            {
                ReleaseOriginalInputDraftFence(acceptedSend);
                await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
            }
            if (_originalWork.IsRetiring) return;
            var owner = RequireChatOriginal();
            await owner.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                owner.RunAcceptedPublicationCallback(() => SetProjectionStatus(committedUserMessageId is null
                    ? "Stopped before sending."
                    : "Message saved. Response stopped. Reopen this chat to see your message."))).GetTask());
        }

        try
        {
        // A shared-composer action can resume this original after asynchronous safety or
        // session work on a pool thread. Composer/scene/timer state belongs to Avalonia's
        // dispatcher, so admit the clear and sending projection through the same owned UI
        // publication path before starting the canonical send. The accepted draft snapshot
        // above remains the only draft this operation may retire or restore.
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            DemandOriginalChatPublication();
            if (acceptedSend is not null && originalConversation.Mode == HavenMode.Chat &&
                !_pendingInstructionPreservesDraft)
            {
                if (acceptedSend.Revision != Volatile.Read(ref _originalComposerRevision) ||
                    acceptedSend.Consumed.Content != _composerInput.Text ||
                    OriginalDraftInputOwner.Id != acceptedSend.Target.Id)
                {
                    exactPayloadChanged = true;
                    return;
                }
                inlineForSend = ChatInlineInput.Capture(acceptedSend.Consumed.Content, instruction, _composerInput.InlineItems);
            }
            if (acceptedSend?.InputFence is not null && originalOptions is null)
                firstChatInput = CaptureFirstChatInput(acceptedSend, originalConversation, originalGeneration, instruction, inlineForSend);
            if (acceptedSend?.InputFence is not null &&
                (firstChatInput is not null || !_unpublishedFreshChat.ContainsKey(originalConversation.Id)))
            {
                // Freeze the actual attachment prompt data and its existing private
                // source guard at the same admitted UI clear. Never combine the
                // captured pending IDs with a later composer's extracted content.
                if (!_pendingAttachmentIds.OrderBy(id => id).SequenceEqual(acceptedSend.Consumed.AttachmentIds))
                {
                    exactPayloadChanged = true;
                    return;
                }
                exactImages = _attachedImages.Count == 0 ? null : _attachedImages.ToArray();
                exactRegisteredContext = BuildRegisteredContext(documentTurn is null ? null : [], instruction, translation);
                exactGenerationOptions = WithAppReferences(CaptureCompactionGenerationOptions(originalConversation) with
                {
                    RequestedOutcome = outcome,
                    InlineInput = inlineForSend,
                    ChatToolScope = EffectiveChatActionMode,
                    TranslationTargets = translationTargets,
                    OfferChatSpaceMemory = _activeAgent is null && _activeInstructions.Count == 0 &&
                        _attachedImages.Count == 0 && _appReferences.Count == 0 && _attachedContext.Count == 0 &&
                        _persistedAttachments.Count == 0 && originalConversation.SpaceId == SpaceRegistry.ChatSpaceId
                }, documentTurn);
            }
            ClearResponseFailureOriginalUi();
            if (regeneration is null) _pendingInstruction = null;
            _redoMessages.Clear();
            // Only a new input consumes a draft. Regeneration owns a send, but leaves draft
            // autosave and pending attachments active until the user explicitly sends them.
            _originalSendInFlight = regeneration is null;
            if (regeneration is null) PublishOriginalComposerText(string.Empty, placeCaretAtEnd: false);
            DemandOriginalChatPublication();
            _bus.Fire("Chat.Composer.Send.Click");
            DemandOriginalChatPublication();
            if (startsNewTask && outcome is { } selectedOutcome)
                _bindTaskOutcome?.Invoke(originalConversation.Id, selectedOutcome);
            CaptureModelWork(admittedModel);
            _isSending = true;
            _sendStartTick = Environment.TickCount64;
            DemandOriginalChatPublication();
            _sendProgressTimer.Start();
            DemandOriginalChatPublication();
            _sendCancellation = CancellationTokenSource.CreateLinkedTokenSource(RequireChatOriginal().Token);
            originalSendCancellation = _sendCancellation;
#if !ANDROID
            _blitzAttachments = regeneration is null ? BlitzWorkReference.Capture(_appReferences) : [];
#endif
            RefreshVisualState();
        }));

        if (exactPayloadChanged)
        {
            ReleaseOriginalInputDraftFence(acceptedSend);
            await AwaitChatOriginalAsync(SetStatusAsync("The attached sources changed before submission. Review them and send again; your input was not sent."));
            return;
        }
        var originalSendToken = (originalSendCancellation
            ?? throw new InvalidOperationException("The original send cancellation source was not admitted.")).Token;
        if (acceptedSend is not null && UsesSharedPersistedChatSnapshot(originalConversation) &&
            _conversations is IConversationAdmittedChatInputRepository && _sessions.SupportsPersistedChatInputAdmission)
        {
            // If this exact snapshot had an in-flight draft acknowledgement, join
            // the SAME captured write before deciding the branch. Never observe a
            // different latest branch or substitute another tab's draft owner.
            if ((acceptedSend.InputFence?.PriorDraftWrite ?? acceptedSend.DraftAcknowledgement) is { } pending)
                await RequireChatOriginal().AwaitAsync(pending);
            if (acceptedSend.Consumed.Conflict is { } draftConflict)
            {
                ReleaseOriginalInputDraftFence(acceptedSend);
                await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
                await AwaitChatOriginalAsync(SetStatusAsync(draftConflict.Message));
                return;
            }
            if (firstChatInput is not null)
            {
                lock (_originalDraftGate)
                    if (!OwnsUnpublishedInput(acceptedSend, originalConversation))
                        throw new InvalidOperationException("The original Chat changed before its first message was saved.");
                admittedPersistedInput = firstChatInput.Intent;
                originalConversation = admittedPersistedInput.Conversation;
            }
            else if (!_unpublishedFreshChat.ContainsKey(originalConversation.Id) &&
                acceptedSend.Consumed.ResolvedBranchId is { } branch)
            {
                if (exactGenerationOptions is null)
                {
                    ReleaseOriginalInputDraftFence(acceptedSend);
                    await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
                    if (!_originalWork.IsRetiring)
                        await AwaitChatOriginalAsync(SetStatusAsync("The saved chat changed while preparing input. Review it and send again."));
                    return;
                }
                ConversationPresentationReader.DemandSameScope(acceptedSend.Target, originalConversation);
                admittedPersistedInput = new(acceptedSend.Target, branch, acceptedSend.Consumed.AttachmentIds)
                {
                    TitleFirstMessage = titleFirst,
                    // Newly published drafts can have a branch before their first
                    // reload. Only a genuinely absent settings row matches them.
                    ExpectedComposerOptions = originalOptions?.Saved ?? (_chatOptionsOwner is null ? null :
                        ConversationComposerOptions.Initial(acceptedSend.Target.Id, branch))
                };
            }
            else if (!acceptedSend.Consumed.LocallyMinted)
            {
                ReleaseOriginalInputDraftFence(acceptedSend);
                // Existing persisted Chat cannot fall back to ambient branch
                // admission. Only an explicitly locally minted first-input
                // lifecycle remains on the older creation path.
                await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
                await AwaitChatOriginalAsync(SetStatusAsync("Reopen the saved chat to verify its original branch before sending. Your input was not sent."));
                return;
            }
        }
        if (admittedPersistedInput is null) ReleaseOriginalInputDraftFence(acceptedSend);
        var now = DateTimeOffset.UtcNow;
        if (_messages.Count == 0 && admittedPersistedInput is null)
        {
            var title = PersistedChatInputIntent.InitialTitle(instruction, inlineForSend?.Items);
            _conversation = _conversation with { Title = title, UpdatedAt = now };
            originalConversation = _conversation;
        }

            if (firstChatInput is not null && (originalSendToken.IsCancellationRequested || _originalWork.IsRetiring))
            {
                await FinishEarlyFirstChatStopAsync();
                return;
            }
            var contextLimit = _preferences.GenerationOptions.ContextLimit;
            if (originalConversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat } &&
                admittedModel.ProviderIdentity is { } routeIdentity && ProfileContexts is { } contexts)
            {
                contextLimit = await AwaitChatOriginalAsync(contexts.ContextLimitAsync(admittedModel, contextLimit, originalSendToken));
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
                {
                    DemandOriginalChatPublication();
                    _lastTurnContext = (CaptureOriginalConversationTarget(), routeIdentity, contextLimit);
                }));
            }

            var sendReportedFailure = false;
            var completedReply = false;
            var questionEndedWithoutAnswer = false;
            var firstUserPublished = false;
            ChatStreamEvent? preflightFailure = null;
            ChatStreamEvent? providerFailure = null;
            var deltaBuffer = new StringBuilder();
            Guid? bufferedMessageId = null;
            var nextDeltaFlushAt = Environment.TickCount64 + 50;

            // The actual Tasks observer may withdraw presentation while a queued UI
            // callback settles. Join that exact callback without demanding a new publication
            // afterwards; its accepted-publication scope checks the same live owner before
            // applying anything. Source/callback faults still propagate through AwaitAsync.
            async Task AwaitOriginalStreamPublicationAsync(Task actual)
            {
                if (initialTaskObservation is null) await AwaitChatOriginalAsync(actual);
                else await RequireChatOriginal().AwaitAsync(actual).ConfigureAwait(false);
            }

            Task InvokeOriginalStreamUiAsync(Action publication) => initialTaskObservation is null
                ? InvokeOriginalChatUiAsync(publication)
                : PublishOriginalInitialTaskUiAsync(publication);

            async Task FlushDeltasAsync()
            {
                if (initialTaskObservation is { IsPresentationRetiring: true }) { deltaBuffer.Clear(); return; }
                if (bufferedMessageId is not { } messageId || deltaBuffer.Length == 0) return;
                var delta = deltaBuffer.ToString();
                deltaBuffer.Clear();
                await AwaitOriginalStreamPublicationAsync(InvokeOriginalStreamUiAsync(() => ApplyOriginalObservedStreamEvent(ChatStreamEvent.AssistantDelta(messageId, delta))));
            }

            void ApplyOriginalObservedStreamEvent(ChatStreamEvent actual)
            {
                if (initialTaskObservation is null)
                {
                    if (actual.Kind is ChatStreamEventKind.QuestionRequired or ChatStreamEventKind.QuestionClosed or ChatStreamEventKind.QuestionAnswered)
                    {
                        if (TryApplyOriginalQuestionStreamEvent(actual, out var terminal) && terminal)
                            questionEndedWithoutAnswer = true;
                    }
                    else
                    {
                        ApplyStreamEvent(actual);
                        // A temporary message lives only in this page. Consume
                        // its exact per-turn selection without claiming a write.
                        if (originalConversation.IsTemporary && _conversation.IsTemporary &&
                            _originalPresentationGeneration == originalGeneration &&
                            actual.Kind == ChatStreamEventKind.UserMessage && acceptedSend is not null &&
                            inlineForSend is not null && actual.Message is { Role: MessageRole.User } temporary &&
                            temporary.ConversationId == originalConversation.Id && temporary.Content == instruction &&
                            ChatInlineInput.Read(temporary).SequenceEqual(inlineForSend.Items))
                            RetireTurnSelections(acceptedSend, inlineForSend);
                        if (actual.Kind == ChatStreamEventKind.AssistantCompleted &&
                            actual.Message is { Role: MessageRole.Assistant } reply && reply.ConversationId == originalConversation.Id)
                        {
                        replyFinished = true;
                        completedReply = actual.QueueContinuationModel is { } finished && finished == _queueFlight?.Model;
                    }
                        if (firstChatInput is not null && actual.Kind == ChatStreamEventKind.UserMessage &&
                            actual.Message is { Role: MessageRole.User } user && user.Id == committedUserMessageId &&
                            user.ConversationId == firstChatInput.Intent.Conversation.Id)
                            firstUserPublished = true;
                    }
                }
                else if (!initialTaskObservation.IsPresentationRetiring)
                    initialTaskObservation.InvokeOriginalPresentationCallback(() => ApplyStreamEvent(actual));
            }

            async Task PublishOriginalStreamEventAsync(ChatStreamEvent streamEvent)
            {
                if (initialTaskObservation is { IsPresentationRetiring: true }) return;
                if (streamEvent.Kind == ChatStreamEventKind.AssistantDelta && streamEvent.MessageId is { } deltaMessageId)
                {
                    if (bufferedMessageId is not null && bufferedMessageId != deltaMessageId) await AwaitOriginalStreamPublicationAsync(FlushDeltasAsync());
                    bufferedMessageId = deltaMessageId;
                    deltaBuffer.Append(streamEvent.Delta);
                    if (Environment.TickCount64 < nextDeltaFlushAt) return;
                    await AwaitOriginalStreamPublicationAsync(FlushDeltasAsync());
                    nextDeltaFlushAt = Environment.TickCount64 + 50;
                    return;
                }
                if (streamEvent.Kind == ChatStreamEventKind.ProviderFailed)
                {
                    sendReportedFailure = true;
                    providerFailure = streamEvent;
                    return;
                }
                // The UserMessage event is PRESENTATION ONLY: the session yields it before the
                // actual conversation/message writes, so it is never accepted-input evidence.
                // PermissionRequired is a non-terminal inline approval card, not a failed send.
                if (streamEvent.Kind == ChatStreamEventKind.PreflightFailed)
                    sendReportedFailure = true;
                if (streamEvent.Kind == ChatStreamEventKind.PreflightFailed)
                    preflightFailure = streamEvent;
                await AwaitOriginalStreamPublicationAsync(FlushDeltasAsync());
                await AwaitOriginalStreamPublicationAsync(InvokeOriginalStreamUiAsync(() => ApplyOriginalObservedStreamEvent(streamEvent)));
            }
            if (originalConversation.Mode == HavenMode.Tasks && !discussion)
            {
                var actualModel = admittedModel;
                var actualEffort = _effortOverride ?? _preferences.DefaultEffort;
                var actualAgentName = _activeAgent?.Name ?? "Haven";
                var actualAgentInstructions = _activeAgent?.Instructions ?? string.Empty;
                var actualImages = _attachedImages.Count == 0 ? null : _attachedImages.ToArray();
                var actualPrompts = _activeInstructions.Select(item => new ActivePrompt(item.Name, item.IconKey, item.Persists, item.Instructions)).ToArray();
                var actualRegisteredContext = BuildRegisteredContext();
                var actualGenerationOptions = WithAppReferences(
                    _preferences.GenerationOptions with { SpecialistId = _activeAgent?.Id, RequestedOutcome = outcome, ContextLimit = contextLimit });
                var actualFilePermission = _preferences.FilePermission;
                var actualCommandPermission = _preferences.CommandPermission;
                var actualBrowserPermission = _preferences.BrowserPermission;
                var actualCapabilities = ActiveCapabilitiesForCurrentChat();
                var actualObservationToken = originalSendToken;
                initialTaskObservation = CaptureOriginalInitialTaskObservation(originalConversation,
                    () => _sessions.StartObservedOriginalTaskSendAsync(originalConversation, instruction,
                        actualModel, actualEffort, [], actualAgentName, actualAgentInstructions, DuoMode.Solo,
                        null, null, null, actualImages, actualObservationToken,
                        prompts: actualPrompts, registeredContext: actualRegisteredContext,
                        generationOptions: actualGenerationOptions, filePermission: actualFilePermission,
                        commandPermission: actualCommandPermission, browserPermission: actualBrowserPermission,
                        availableCapabilities: actualCapabilities, existingUserInput: regeneration?.UserInput), PublishOriginalStreamEventAsync);
                initialTaskObservation.BeginOriginalAcquisition(); // Exact holder/callback capture precede callbacks.
                var actualObservation = await RequireChatOriginal().AwaitAsync(initialTaskObservation.ActualObservation).ConfigureAwait(false);
                if (initialTaskObservation.IsPresentationRetiring || _originalWork.IsRetiring) return;
                if (actualObservation?.Disposition == TaskRunInitialChatObservationDisposition.ObservationDetached)
                {
                    await AwaitChatOriginalAsync(SetStatusAsync("Task presentation detached; its original work remains owned by Haven."));
                    return; // No completion, cancellation or replacement Task is inferred.
                }
            }
            else
            {
                // Keep source acquisition, including retirement cleanup, on this SAME
                // admitted Send original. Presentation retains its publication guards.
                var original = RequireChatOriginal();
                questionRegistration = RegisterOriginalQuestionSend(admittedPersistedInput, originalSendCancellation, original);
                if (firstChatInput is not null && (originalSendToken.IsCancellationRequested || _originalWork.IsRetiring))
                {
                    await FinishEarlyFirstChatStopAsync();
                    return;
                }
                if (firstChatInput is not null && questionRegistration is null)
                    throw new InvalidOperationException("The original Spaces session changed. Your message was not sent.");
                var sendAgent = firstChatInput is null ? _activeAgent : null;
                await original.ReadStreamAsync(_sessions.SendWithCommittedInputFromOriginalAsync(
                               admittedPersistedInput,
                               admittedPersistedInput is null ? null : async (admission, _) =>
                               {
                                   if (admission.Receipt is { } exact)
                                       await OnInputCommittedAsync(exact.Message, exact);
                                   else
                                   {
                                       persistedInputRefusal = admission.RefusalMessage;
                                       ReleaseOriginalInputDraftFence(acceptedSend);
                                   }
                               },
                               original.RunAcceptedSourceCallback,
                               originalConversation,
                               instruction,
                               admittedModel,
                               firstChatInput?.Effort ?? _effortOverride ?? _preferences.DefaultEffort,
                               selectedForSend,
                               sendAgent?.Name ?? "Haven",
                               sendAgent?.Instructions ?? string.Empty,
                               DuoMode.Solo,
                               null,
                               null,
                               null,
                               admittedPersistedInput is not null ? exactImages :
                                   regeneration is null ? (_attachedImages.Count == 0 ? null : _attachedImages.ToArray()) : regeneration.Images,
                               originalSendToken,
                               prompts: firstChatInput is not null ? [] :
                                   _activeInstructions.Select(item => new ActivePrompt(item.Name, item.IconKey, item.Persists, item.Instructions)).ToArray(),
                               registeredContext: admittedPersistedInput is not null ? exactRegisteredContext :
                                   BuildRegisteredContext(documentTurn is null ? regeneration?.AttachmentContext : [], instruction, translation),
                               generationOptions: admittedPersistedInput is not null
                                   ? (exactGenerationOptions ?? throw new InvalidOperationException("The original accepted input context is unavailable."))
                                       with { ContextLimit = contextLimit, ExpectedModelProfile = ProfileContexts?.ProfileId }
                                   : WithAppReferences(CaptureCompactionGenerationOptions(originalConversation) with
                               {
                                   RequestedOutcome = outcome,
                                   InlineInput = inlineForSend,
                                   ChatToolScope = EffectiveChatActionMode,
                                   ContextLimit = contextLimit,
                                   ExpectedModelProfile = ProfileContexts?.ProfileId,
                                   TranslationTargets = translationTargets,
                                   OfferChatSpaceMemory = regeneration is null && _activeAgent is null &&
                                       _activeInstructions.Count == 0 && _attachedImages.Count == 0 &&
                                       _appReferences.Count == 0 && _attachedContext.Count == 0 && _persistedAttachments.Count == 0 &&
                                       originalConversation.SpaceId == SpaceRegistry.ChatSpaceId
                               }, documentTurn),
                               filePermission: _preferences.FilePermission,
                               commandPermission: _preferences.CommandPermission,
                               browserPermission: _preferences.BrowserPermission,
                               availableCapabilities: availableForSend,
                               taskExecutionIntent: TaskRunExecutionIntent.OrdinaryConversation,
                               userInputCommitted: (committedInput, _) => OnInputCommittedAsync(committedInput), expectedBranchId: regeneration?.BranchId,
                               existingUserInput: regeneration?.UserInput), PublishOriginalStreamEventAsync).ConfigureAwait(false);
                // An exact cancelled pre-write read can settle normally after
                // the original cleanup joins. A faulted or uncertain writer
                // cannot reach this path; preserve the normal failure handling.
                if (firstChatInput is not null && originalSendToken.IsCancellationRequested &&
                    !firstUserPublished && !sendReportedFailure && persistedInputRefusal is null)
                {
                    await FinishEarlyFirstChatStopAsync();
                    return;
                }
            }
            if (!_originalWork.IsRetiring)
                await AwaitOriginalStreamPublicationAsync(FlushDeltasAsync());
            if (persistedInputRefusal is not null)
            {
                // An expected storage admission refusal returned no accepted message,
                // and performed no provider work. Recover only this original input.
                await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
                if (!_originalWork.IsRetiring)
                    await AwaitChatOriginalAsync(SetStatusAsync(persistedInputRefusal));
                return;
            }
            if (admittedPersistedInput is null && !sendReportedFailure &&
                committedUserMessageId is { } userMessageId && acceptedSend is { Consumed.AttachmentIds.Length: > 0 })
                await AwaitChatOriginalAsync(AssociatePendingAttachmentsWithUserMessageAsync(userMessageId, acceptedSend, RequireChatOriginal().Token));
            // A refused preflight or a FAILED write after the presentation-only event never
            // owned a committed user message: keep the unsent text in the composer and in the
            // canonical draft instead of losing it to the send's clear. The restore reads and
            // writes the live composer control, so it must run on the UI thread.
            if (sendReportedFailure && committedUserMessageId is null)
                await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
            if (!_originalWork.IsRetiring && CanonicalPermissionWaiting is null)
            {
                if (providerFailure is not null)
                    await ShowResponseFailureAsync(committedUserMessageId, admittedModel, null,
                        providerFailure.EmptyReview
                            ? "The model finished reviewing without an answer. Retry or choose Quick Response."
                            : DescribeProviderStatus(providerFailure.ProviderStatus));
                else if (preflightFailure is not null)
                {
                    if (originalConversation.Mode == HavenMode.Tasks && committedUserMessageId is null)
                        committedUserMessageId = await ResolvePersistedFailedUserMessageIdAsync(originalConversation.Id);
                    await ShowResponseFailureAsync(committedUserMessageId, admittedModel, null,
                        DescribePreflightFailure(preflightFailure));
                }
                else if (!questionEndedWithoutAnswer)
                    await AwaitChatOriginalAsync(SetStatusAsync(string.Empty));
                advanceQueue = completedReply && committedUserMessageId is not null && !sendReportedFailure &&
                    !questionEndedWithoutAnswer && !originalSendToken.IsCancellationRequested && initialTaskObservation is null;
                // Keep the actual original question's terminal no-answer status.
                // Do not imply completion or persist a fabricated assistant row.
            }
        }
        catch (OperationCanceledException originalCaughtCause)
        {
            ReleaseOriginalInputDraftFence(acceptedSend);
            RetainHandledOriginalChatCause(originalCaughtCause);
            if (committedUserMessageId is null) await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
            var taskStopOwnsOutcome = IsOriginalTaskStopRequested(initialTaskObservation);
            if (!_originalWork.IsRetiring && !taskStopOwnsOutcome)
                await AwaitChatOriginalAsync(SetStatusAsync("Response stopped."));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            ReleaseOriginalInputDraftFence(acceptedSend);
            RetainHandledOriginalChatCause(exception);
            if (originalConversation.Mode == HavenMode.Tasks && committedUserMessageId is null)
                committedUserMessageId = await ResolvePersistedFailedUserMessageIdAsync(originalConversation.Id);
            if (committedUserMessageId is null) await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
            if (!_originalWork.IsRetiring && !(IsOriginalTaskStopRequested(initialTaskObservation) && IsCancellationFailure(exception)))
                await ShowResponseFailureAsync(committedUserMessageId, admittedModel, exception);
        }
        catch (AggregateException exception)
        {
            ReleaseOriginalInputDraftFence(acceptedSend);
            // Original source and cleanup ledgers join their exact failures. A refusal
            // before input commitment still owns the accepted draft, even when joined.
            // Retain it before restoration/failure presentation so a publication failure cannot erase it.
            RetainHandledOriginalChatCause(exception);
            if (originalConversation.Mode == HavenMode.Tasks && committedUserMessageId is null)
                committedUserMessageId = await ResolvePersistedFailedUserMessageIdAsync(originalConversation.Id);
            if (committedUserMessageId is null) await RestoreUnsentOriginalInstructionIfUnchangedUiAsync();
            if (!_originalWork.IsRetiring && !(IsOriginalTaskStopRequested(initialTaskObservation) && IsCancellationFailure(exception)))
                await ShowResponseFailureAsync(committedUserMessageId, admittedModel, exception);
            // The actual provider/cleanup causes remain retained for close and observation;
            // the user-facing outcome is the canonical failed-response CUI with Retry/Change
            // model, not the shared composer's generic "action could not complete" banner.
        }
        finally
        {
            ReleaseOriginalInputDraftFence(acceptedSend);
            var original = RequireChatOriginal();
            if (initialTaskObservation is not null)
            {
                try { await original.AwaitAsync(FinishOriginalInitialTaskObservationAsync(initialTaskObservation)); }
                catch (Exception cause) { original.Retain(cause); }
            }
            try
            {
                if (!replyFinished && initialTaskObservation is null && admittedUser is not null && acceptedBranch is { } branch &&
                    originalConversation.Mode == HavenMode.Chat && originalConversation.SpaceId == SpaceRegistry.ChatSpaceId &&
                    originalSendCancellation is { IsCancellationRequested: true } stopped &&
                    ReferenceEquals(Volatile.Read(ref _requestedResponseStop), stopped) && !_originalWork.IsRetiring)
                    await original.AwaitAsync(FinishStoppedReplyAsync(stopped, originalGeneration, branch, admittedUser));
            }
            finally { await original.AwaitAsync(FinishOriginalSendAsync(originalSendCancellation, advanceQueue)); }
        }
    }

    private static bool IsCancellationFailure(Exception exception)
    {
        if (exception is OperationCanceledException) return true;
        if (exception is AggregateException aggregate)
            return aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsCancellationFailure);
        return exception.InnerException is { } inner && !ReferenceEquals(inner, exception) && IsCancellationFailure(inner);
    }

    private async Task PublishOriginalInitialTaskUiAsync(Action publication)
    {
        var original = RequireChatOriginal();
        var actual = Dispatcher.UIThread.InvokeAsync(() =>
            original.RunAcceptedPublicationCallback(publication)).GetTask();
        await original.AwaitAsync(actual).ConfigureAwait(false);
    }

    private void OnDualToggleRequested(object? sender, EventArgs e) => RunOriginalChatNotification(() => OnDualToggleRequestedOriginalBody(sender, e));

    private void OnDualToggleRequestedOriginalBody(object? sender, EventArgs e)
    {
        if (_originalWork.IsRetiring) return;
        _ = RunChatOriginalAsync(() => OnDualToggleRequestedOriginalBodyAsync(sender, e));
    }

    private async Task OnDualToggleRequestedOriginalBodyAsync(object? sender, EventArgs e)
    {
        if (_dual is null) return;
        var activating = !_dual.IsActive;
        _dual.SetActive(activating);
        _scene.SetDualActive(activating);
        if (!activating)
        {
            SetProjectionStatus("Dual-model comparison off.");
            return;
        }
        if (_dual.SecondModelKey is not null)
        {
            SetProjectionStatus($"Dual-model comparison on — Model A {_selectedModel?.Name ?? "?"} vs {_dual.SecondModelKey}. Session only; nothing is saved.");
            return;
        }
        await AwaitChatOriginalAsync(TryAutoSelectDualSecondModelAsync());
    }

    /// <summary>Picks a sensible default Model B from the same installed-model list the model picker uses.</summary>
    private Task TryAutoSelectDualSecondModelAsync() => RunChatNestedOriginalAsync(() => TryAutoSelectDualSecondModelOriginalBodyAsync());

    private async Task TryAutoSelectDualSecondModelOriginalBodyAsync()
    {
        var controller = _dual!;
        try
        {
            var models = await AwaitChatOriginalAsync(_ollama.GetModelsAsync(RequireChatOriginal().Token));
            if (_dual != controller || !controller.IsActive) return;
            var primary = _selectedModel?.Name;
            var candidate = models.Select(model => model.Name)
                .FirstOrDefault(name => !string.Equals(name, primary, StringComparison.OrdinalIgnoreCase))
                ?? models.FirstOrDefault()?.Name;
            if (candidate is null)
            {
                SetProjectionStatus("Dual mode is on, but choose another available model for Model B.");
                return;
            }
            controller.SetSecondModel(candidate);
            _scene.SetDualSecondModel(candidate);
            SetProjectionStatus($"Dual-model comparison on — Model A {primary ?? "primary"} vs {candidate}. Session only; nothing is saved.");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            RetainHandledOriginalChatCause(exception);
            SetProjectionStatus("Dual mode is on, but installed models could not be listed: " + exception.Message);
        }
    }

    private void OnDualModelPickerRequested(object? sender, EventArgs e) => RunOriginalChatNotification(() => OnDualModelPickerRequestedOriginalBody(sender, e));

    private void OnDualModelPickerRequestedOriginalBody(object? sender, EventArgs e)
    {
        if (_originalWork.IsRetiring) return;
        _ = RunChatOriginalAsync(() => OnDualModelPickerRequestedOriginalBodyAsync(sender, e));
    }

    private async Task OnDualModelPickerRequestedOriginalBodyAsync(object? sender, EventArgs e)
    {
        try
        {
            var models = await AwaitChatOriginalAsync(_ollama.GetModelsAsync(RequireChatOriginal().Token));
            var primary = _selectedModel?.Name;
            var keys = models.Select(model => model.Name)
                .Where(name => !string.Equals(name, primary, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (keys.Length == 0) keys = models.Select(model => model.Name).ToArray();
            if (keys.Length == 0)
            {
                SetProjectionStatus("Choose two available models to compare replies.");
                return;
            }
            _scene.ShowDualModelChoices(keys);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            RetainHandledOriginalChatCause(exception);
            SetProjectionStatus("Installed models could not be listed: " + exception.Message);
        }
    }

    private void OnDualSecondModelChosen(object? sender, string modelKey) => RunOriginalChatNotification(() => OnDualSecondModelChosenOriginalBody(sender, modelKey));

    private void OnDualSecondModelChosenOriginalBody(object? sender, string modelKey)
    {
        if (_originalWork.IsRetiring) return;
        if (_dual is null || string.IsNullOrWhiteSpace(modelKey)) return;
        _dual.SetSecondModel(modelKey);
        _scene.SetDualSecondModel(modelKey);
        SetProjectionStatus($"Model B set to {modelKey}.");
    }

    /// <summary>
    /// Runs the side-by-side dual comparison instead of the persisted chat pipeline. Deliberately
    /// session-only and non-streaming: both sides render once from CompleteAsync results and are never
    /// written to conversation storage; per-side failures stay visible on their own labelled block.
    /// </summary>
    private Task RunDualComparisonAsync(string instruction, ModelDescriptor admittedModel) => RunChatNestedOriginalAsync(() => RunDualComparisonOriginalBodyAsync(instruction, admittedModel));

    private async Task RunDualComparisonOriginalBodyAsync(string instruction, ModelDescriptor admittedModel)
    {
        var controller = _dual!;
        var primaryKey = admittedModel.Name;
        CancellationTokenSource? originalSendCancellation = null;
        try
        {
        _pendingInstruction = null;
        _redoMessages.Clear();
        // The dual-comparison send is SESSION ONLY: it persists no canonical user message, so
        // its programmatic clear must not delete the canonical draft. The text is restored
        // below and keeps owning its draft.
        _originalSendInFlight = true;
        PublishOriginalComposerText(string.Empty, placeCaretAtEnd: false);
        DemandOriginalChatPublication();
        _bus.Fire("Chat.Composer.Send.Click");
        DemandOriginalChatPublication();
        CaptureModelWork(admittedModel, controller.SecondModelKey);
        _isSending = true;
        _sendStartTick = Environment.TickCount64;
        DemandOriginalChatPublication();
        _sendProgressTimer.Start();
        DemandOriginalChatPublication();
        _sendCancellation = CancellationTokenSource.CreateLinkedTokenSource(RequireChatOriginal().Token);
        originalSendCancellation = _sendCancellation;
        RefreshVisualState();
        var dualSendToken = (originalSendCancellation ?? throw new InvalidOperationException(
            "The original dual-comparison cancellation source was not admitted.")).Token;

        var now = DateTimeOffset.UtcNow;
        if (_messages.Count == 0)
        {
            var title = PersistedChatInputIntent.InitialTitle(instruction);
            _conversation = _conversation with { Title = title, UpdatedAt = now };
        }
        UpsertMessage(new ChatMessage(Guid.NewGuid(), _conversation.Id, MessageRole.User, instruction, null, null, null, now));
        RefreshMessages();

            var run = await AwaitChatOriginalAsync(controller.RunAsync(
                instruction,
                primaryKey,
                _effortOverride ?? _preferences.DefaultEffort,
                dualSendToken));
            if (run is null)
            {
                await AwaitChatOriginalAsync(SetStatusAsync(controller.SecondModelKey is null
                    ? "Choose Model B beside the composer before running a dual comparison."
                    : "A dual comparison is already running."));
                return;
            }
            AppendDualSide(run.First);
            AppendDualSide(run.Second);
            await AwaitChatOriginalAsync(SetStatusAsync($"Dual comparison complete — Model A {FormatDualSideOutcome(run.First)}, Model B {FormatDualSideOutcome(run.Second)}."));
        }
        catch (OperationCanceledException originalCaughtCause)
        {
            RetainHandledOriginalChatCause(originalCaughtCause);
            await AwaitChatOriginalAsync(SetStatusAsync("Dual comparison stopped."));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            RetainHandledOriginalChatCause(exception);
            await AwaitChatOriginalAsync(SetStatusAsync("9to1 could not complete that dual comparison: " + exception.Message));
        }
        finally
        {
            _originalSendInFlight = false;
            // The dual comparison consumed no canonical user message: the typed text keeps
            // owning its canonical draft instead of being silently deleted by the send clear.
            RestoreUnsentOriginalInstruction(instruction);
            await RequireChatOriginal().AwaitAsync(FinishOriginalSendAsync(originalSendCancellation));
        }
    }

    private void AppendDualSide(DualModelSide side)
    {
        var label = (side.Label == "First" ? "Model A" : "Model B") + $" — {side.ModelKey}";
        var content = side.Succeeded ? side.Content : $"This side failed: {side.Error}";
        var message = new ChatMessage(Guid.NewGuid(), _conversation.Id, MessageRole.Assistant, content, label, side.ModelKey, null, DateTimeOffset.UtcNow);
        UpsertMessage(message);
        RefreshMessage(message);
        ScrollToEndIfFollowing(true);
    }

    private static string FormatDualSideOutcome(DualModelSide side) =>
        $"{side.Duration.TotalSeconds:0.#}s{(side.Succeeded ? string.Empty : " (failed)")}";

    private void ApplyStreamEvent(ChatStreamEvent streamEvent)
    {
        DemandOriginalChatCurrent();
        switch (streamEvent.Kind)
        {
            case ChatStreamEventKind.UserMessage when streamEvent.Message is not null:
                // For Temporary, this page owns the in-memory acceptance;
                // no durable committed-input callback is expected.
                if (_conversation.IsTemporary && streamEvent.Message.ConversationId == _conversation.Id)
                    _startedTemporaryLifecycle.TryAdd(_conversation.Id, 0);
                UpsertMessage(streamEvent.Message);
                RefreshMessages();
                break;
            case ChatStreamEventKind.SteeringAccepted:
                AcknowledgeSteering(streamEvent);
                break;
            case ChatStreamEventKind.AssistantStarted when streamEvent.MessageId is { } assistantId:
                _liveAssistantUpdates = null;
                _liveBudget = streamEvent.DisplayProgress is { } clock ? (assistantId, clock) : null;
                if (streamEvent.DisplayProgress?.Usage is { Limit: > 0 } usage &&
                    _selectedModel?.ProviderIdentity is { } route && streamEvent.Model == _selectedModel.Name)
                    _lastTurnContext = (CaptureOriginalConversationTarget(), route, usage.Limit);
                _streamingMessages.Add(assistantId);
                _thinkingStartTick[assistantId] = Environment.TickCount64;
                _thinkingEndTick.Remove(assistantId);
                if (streamEvent.ProgressOperation is { } operation) _progressOperations[assistantId] = operation;
                UpsertMessage(new ChatMessage(
                    assistantId,
                    _conversation.Id,
                    MessageRole.Assistant,
                    string.Empty,
                    streamEvent.Agent,
                    streamEvent.Model,
                    null,
                    DateTimeOffset.UtcNow));
                StartSteering(streamEvent);
                RefreshMessages();
                break;
            case ChatStreamEventKind.AssistantUpdate when streamEvent.Updates is { } updates:
            {
                var id = updates.MessageId;
                if (streamEvent.MessageId != id || streamEvent.ProgressOperation != updates.OperationId ||
                    updates.ParticipantId is not null || !_streamingMessages.Contains(id) ||
                    !_progressOperations.TryGetValue(id, out var operationId) || operationId != updates.OperationId ||
                    !_messages.Any(item => item.Id == updates.UserMessageId && item.Role == MessageRole.User &&
                        item.ConversationId == _conversation.Id)) break;
                var reply = _messages.FirstOrDefault(item => item.Id == id && item.Role == MessageRole.Assistant);
                if (reply is null || DisplayedProgressOwner(reply) is not { } owner ||
                    !updates.Matches(owner.Conversation, owner.Branch, id)) break;
                var followLatest = IsFollowingLatest();
                _liveAssistantUpdates = (owner.Generation, updates);
                RefreshMessage(reply);
                ScrollToEndIfFollowing(followLatest);
                break;
            }
            case ChatStreamEventKind.AssistantDelta when streamEvent.MessageId is { } deltaId:
            {
                var followLatest = IsFollowingLatest();
                var index = _messages.FindIndex(message => message.Id == deltaId);
                if (index < 0) break;
                _messages[index] = _messages[index] with { Content = _messages[index].Content + (streamEvent.Delta ?? string.Empty) };
                RefreshMessage(_messages[index]);
                ScrollToEndIfFollowing(followLatest);
                break;
            }
            case ChatStreamEventKind.ThinkingDelta:
                // Refresh public stage durations on the existing one-second timer.
                // A private token never becomes transcript content or metadata.
                break;
            case ChatStreamEventKind.AssistantCompleted when streamEvent.Message is not null:
            {
                var followLatest = IsFollowingLatest();
                _streamingMessages.Remove(streamEvent.Message.Id);
                _progressOperations.Remove(streamEvent.Message.Id);
                RetireSettledApproval(streamEvent.Message.Id);
                if (_liveAssistantUpdates?.Batch.MessageId == streamEvent.Message.Id) _liveAssistantUpdates = null;
                if (_thinkingStartTick.ContainsKey(streamEvent.Message.Id) && !_thinkingEndTick.ContainsKey(streamEvent.Message.Id))
                    _thinkingEndTick[streamEvent.Message.Id] = Environment.TickCount64;
                UpsertMessage(streamEvent.Message);
                if (CurrentInlinePermission()?.OwnerReceipt is OrdinaryPermissionOwner permission &&
                    permission.AssistantMessageId == streamEvent.Message.Id)
                {
                    DismissInlinePermission();
                }
                RefreshMessage(streamEvent.Message);
                ScrollToEndIfFollowing(followLatest);
                break;
            }
            case ChatStreamEventKind.ToolActivity when streamEvent.ToolActivity is { } activity && streamEvent.MessageId is { } toolMessageId:
            {
                var followLatest = IsFollowingLatest();
                
                RetireSettledApproval(toolMessageId, activity);
                var toolMessageIndex = _messages.FindIndex(message => message.Id == toolMessageId);
                if (toolMessageIndex >= 0)
                {
                    _messages[toolMessageIndex] = ChatTranscriptMetadata.AppendToolActivity(_messages[toolMessageIndex], activity);
                    RefreshMessage(_messages[toolMessageIndex]);
                    ScrollToEndIfFollowing(followLatest);
                }
                break;
            }
            case ChatStreamEventKind.PermissionRequired:
                if (_conversation.Mode == HavenMode.Tasks && streamEvent.CanonicalTaskContext is not null)
                    PresentOriginalCanonicalPermissionObservation(streamEvent);
                else
                    PresentInlinePermissionObservation(streamEvent);
                break;
            case ChatStreamEventKind.PreflightFailed:
                SetProjectionStatus(streamEvent.PreflightResult is { Missing.Count: > 0 } preflight
                    ? string.Join(" ", preflight.Missing.Select(item => item.Reason))
                    : "The selected model cannot complete this request.");
                break;
        }
    }

    private void PresentOriginalCanonicalPermissionObservation(ChatStreamEvent actualEvent)
    {
        DemandOriginalChatPublication();
        var captured = CaptureCanonicalPermissionObservation(_conversation, actualEvent);
        _canonicalPermissionWaiting = captured;
        _canonicalPermissionWaitingGeneration = _originalPresentationGeneration;
        EnsureNativeTaskPermissionWatch();
        // The actual stream has returned its suspended observation after cleanup.
        // Stop the live streaming decoration; do not synthesize AssistantCompleted,
        // persist a successful assistant result or change the canonical run state.
        _streamingMessages.Remove(captured.AssistantMessageId);
        if (_thinkingStartTick.ContainsKey(captured.AssistantMessageId) && !_thinkingEndTick.ContainsKey(captured.AssistantMessageId))
            _thinkingEndTick[captured.AssistantMessageId] = Environment.TickCount64;
        DemandOriginalChatPublication();
        var message = _messages.FirstOrDefault(item => item.Id == captured.AssistantMessageId);
        if (message is not null) RefreshMessage(message);
        DemandOriginalChatPublication();
        SetProjectionStatus(FormatCanonicalPermissionObservation(captured));
        DemandOriginalChatPublication();
    }

    private ChatPermissionPresentation? CurrentInlinePermission()
    {
        var presentation = _inlinePermissionPresentation;
        return !_disposed && !_originalWork.IsRetiring &&
            presentation?.OwnerReceipt is OrdinaryPermissionOwner receipt &&
            receipt.Target == CaptureOriginalConversationTarget() && IsOriginalApprovalPending(receipt)
            ? presentation : null;
    }

    private bool IsOriginalApprovalPending(OrdinaryPermissionOwner receipt)
    {
        if (receipt.OriginalSend is null) return true; // Existing unbound presentation.
        return _isSending && ReferenceEquals(_sendCancellation, receipt.OriginalSend) &&
            !receipt.OriginalSend.IsCancellationRequested && _streamingMessages.Contains(receipt.AssistantMessageId) &&
            _progressOperations.TryGetValue(receipt.AssistantMessageId, out var operation) &&
            operation == receipt.Request.ExecutionId && _sessions.Remediations?.CanResume(receipt.Request.Id) == true;
    }

    // Refreshing the display never resolves, cancels or reissues a request.
    // Older cards and other calls on the same reply cannot close this one.
    private void RetireSettledApproval(Guid? assistantId = null, ToolActivity? activity = null)
    {
        if (_disposed || _originalWork.IsRetiring ||
            _inlinePermissionPresentation?.OwnerReceipt is not OrdinaryPermissionOwner { OriginalSend: not null } receipt ||
            receipt.Target != CaptureOriginalConversationTarget() ||
            assistantId is { } id && receipt.AssistantMessageId != id ||
            activity is not null && activity.InvocationEvidence?.Any(row => row.InvocationId == receipt.Request.ActionId) != true ||
            IsOriginalApprovalPending(receipt)) return;
        DismissInlinePermission();
    }

    private void DismissInlinePermission()
    {
        // The card and its user-facing instruction have the same lifetime.
        // A Debug receipt cannot clear this instruction or another request.
        _inlinePermissionPresentation = null;
        _inlinePermissionCard.Refresh();
        if (_inlinePermissionPresentation is null && _projectionStatus == WaitingForToolApproval)
            SetProjectionStatus(null);
    }

    private void PresentInlinePermissionObservation(ChatStreamEvent actualEvent)
    {
        DemandOriginalChatPublication();
        if (actualEvent.CanonicalTaskContext is not null ||
            actualEvent.MessageId is not { } assistantId || assistantId == Guid.Empty ||
            actualEvent.PermissionRequest is not { } request ||
            !ChatPermissionPresentation.IsInlinePermission(request) ||
            _submittedInlinePermissionRequests.Contains(request.Id)) return;
        var active = actualEvent.ProgressOperation;
        if (active is not null && (active != request.ExecutionId || request.ActionId == Guid.Empty || _sendCancellation is null))
            return;
        var owner = new OrdinaryPermissionOwner(request, CaptureOriginalConversationTarget(), assistantId,
            active is null ? null : _sendCancellation);
        if (!IsOriginalApprovalPending(owner)) return;
        _inlinePermissionPresentation = new(request.Id, request.Title, request.Explanation,
            Array.AsReadOnly(request.AllowedActions.ToArray()),
            _sessions.Remediations is not null && ChatPermissionPresentation.IsWaiting(request), owner);
        _inlinePermissionCard.Refresh();
        SetProjectionStatus(WaitingForToolApproval);
    }

    private Task ResolveInlinePermissionAsync(ChatPermissionIntent intent, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (intent.Presentation.OwnerReceipt is not OrdinaryPermissionOwner receipt ||
            !ReferenceEquals(CurrentInlinePermission(), intent.Presentation))
            throw new InvalidOperationException("The original Chat permission request is no longer current.");
        var remediations = _sessions.Remediations ??
            throw new InvalidOperationException("Permission resolution is unavailable for this Chat surface.");
        return RunChatOriginalAsync(async () =>
        {
            var original = RequireChatOriginal();
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, original.Token);
            scope.Token.ThrowIfCancellationRequested();
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                // Revalidate on the exact current original and UI owner immediately before
                // claiming the decision. A stale control, string or other conversation
                // cannot select whichever request happened to arrive most recently.
                if (!ReferenceEquals(CurrentInlinePermission(), intent.Presentation) ||
                    !intent.Presentation.CanRespond ||
                    !receipt.Request.AllowedActions.Any(choice => choice.Equals(intent.Action, StringComparison.OrdinalIgnoreCase)) ||
                    !_submittedInlinePermissionRequests.Add(receipt.Request.Id))
                    throw new InvalidOperationException("The original Chat permission request changed or does not offer that action.");
                DismissInlinePermission();
                if (CurrentInlinePermission() is null)
                    ShowComposerDiagnostic("Submitting permission response…");
            }));
            try
            {
                // The canonical action continuation remains the same. This presentation
                // never declares a grant before the actual owner accepts the decision.
                original.DemandPublication();
                scope.Token.ThrowIfCancellationRequested();
                await AwaitChatOriginalAsync(remediations.ResolveActionAsync(receipt.Request.Id, intent.Action, scope.Token));
                await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
                {
                    if (CurrentInlinePermission() is null)
                        ShowComposerDiagnostic("Permission response recorded");
                }));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The actual failure may have happened after the durable decision. Do not
                // automatically retry or reissue a previous permission card.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!_disposed && !_originalWork.IsRetiring && receipt.Target == CaptureOriginalConversationTarget() &&
                        CurrentInlinePermission() is null)
                        SetProjectionStatus("Could not apply permission response: " + error.Message);
                }).GetTask().ConfigureAwait(false);
                throw;
            }
        });
    }

    internal static ChatCanonicalPermissionWaitingObservation CaptureCanonicalPermissionObservation(
        Conversation originalConversation, ChatStreamEvent actualEvent)
    {
        var context = actualEvent.CanonicalTaskContext;
        var request = actualEvent.PermissionRequest;
        if (originalConversation.Mode != HavenMode.Tasks || actualEvent.Kind != ChatStreamEventKind.PermissionRequired ||
            actualEvent.MessageId is not { } messageId || messageId == Guid.Empty || context is null || request is null ||
            context.TaskId == Guid.Empty || context.ContextId != originalConversation.Id || context.ExecutionId == Guid.Empty ||
            context.PersistenceRevision <= 0 || request.Id == Guid.Empty || request.ActionId == Guid.Empty || request.ExecutionId != context.ExecutionId ||
            request.Type != RemediationType.PermissionRequest)
            throw new InvalidOperationException("The permission observation does not identify this original canonical task context.");
        return new(messageId, request, context); // Keep the actual source-returned objects and identities.
    }

    internal static string FormatCanonicalPermissionObservation(ChatCanonicalPermissionWaitingObservation actual)
    {
        var request = actual.PermissionRequest;
        var phase = request.State is RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended
            ? "Waiting for permission" : "Permission response recorded";
        return phase + ": " + request.Title + " " + request.Explanation +
            " This task is suspended. A recorded response does not start or retry the task.";
    }

    private void RefreshMessages()
    {
        DemandOriginalChatCurrent();
        if (!Dispatcher.UIThread.CheckAccess())
        {
            _ = RunChatOriginalAsync(async () => await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(RefreshMessages)));
            return;
        }
        var followLatest = IsFollowingLatest();
        if (_responseFailure is { UserMessageId: { } failedMessageId } &&
            !_messages.Any(message => message.Id == failedMessageId && message.Role == MessageRole.User))
            ClearResponseFailureOriginalUi();
        PruneGeneratedSurfaces();
        PresentConversationHeader();
        var sceneMessages = _messages.Select(BuildSceneMessage).ToArray();
        DemandOriginalChatCurrent();
        _scene.SyncMessages(sceneMessages);
        DemandOriginalChatCurrent();
        foreach (var message in _messages.Where(message => message.Role == MessageRole.Assistant)) RefreshGeneratedContent(message);
        if (_lastReportedHasStarted != HasStarted)
        {
            _lastReportedHasStarted = HasStarted;
            ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        }
        PublishProjectionState();
        ScrollToEndIfFollowing(followLatest);
    }

    private void RefreshMessage(ChatMessage message)
    {
        DemandOriginalChatCurrent();
        // One exact message refresh owns the display text and generated surfaces from
        // the same parse; standalone full-transcript callers still parse their own input.
        var directive = message.Role == MessageRole.Assistant && _conversation.SpaceId != SpaceRegistry.TranslateSpaceId
            ? GenUiChatDirectiveParser.Parse(message.Content)
            : new GenUiChatDirectiveParseResult(message.Content, [], null, false);
        DemandOriginalChatCurrent();
        _scene.UpdateMessage(BuildSceneMessage(message, directive));
        DemandOriginalChatCurrent();
        if (message.Role == MessageRole.Assistant && _conversation.SpaceId != SpaceRegistry.TranslateSpaceId)
            RefreshGeneratedContent(message, directive);
        PublishProjectionState();
    }

    private bool IsFollowingLatest() => _scene.IsFollowingLatest;

    private void ScrollToEndIfFollowing(bool wasFollowing)
    {
        if (!wasFollowing || _originalWork.IsRetiring) return;
        // The queued scroll is a presentation follow-up for the conversation that owned it at
        // admission. If a newer Load/Fresh transition legitimately replaced that conversation
        // before the background callback ran, the scroll settles with NO EFFECT — it is a normal
        // replacement, not a fault, and it must never publish onto the new target. Any other
        // failure (including a refusal from a terminal original) is still retained exactly.
        _ = RunChatOriginalAsync(async () =>
        {
            var original = RequireChatOriginal();
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(
                () => original.RunAcceptedPublicationCallback(_scene.ScrollToEnd),
                DispatcherPriority.Background).GetTask()).ConfigureAwait(false);
        });
    }

    private ChatSceneMessage BuildSceneMessage(ChatMessage message)
    {
        var directive = message.Role == MessageRole.Assistant && _conversation.SpaceId != SpaceRegistry.TranslateSpaceId
            ? GenUiChatDirectiveParser.Parse(message.Content)
            : new GenUiChatDirectiveParseResult(message.Content, [], null, false);
        return BuildSceneMessage(message, directive);
    }

    private ChatSceneMessage BuildSceneMessage(ChatMessage message, GenUiChatDirectiveParseResult directive)
    {
        var display = directive.DisplayContent;
        if (message.Role == MessageRole.Assistant && string.IsNullOrWhiteSpace(display) && directive.HasDirective &&
            directive.Requests.Count == 0 && _streamingMessages.Contains(message.Id))
            display = "Preparing interactive content…";
        var isStreaming = _streamingMessages.Contains(message.Id);
        var progress = default(ChatResponseProgress);
        if (message.Role == MessageRole.Assistant)
        {
            var live = isStreaming && _progressOperations.TryGetValue(message.Id, out var operation) &&
                _sessions.CurrentExecution is { } current && current.OperationId == operation ? current : null;
            var elapsed = _thinkingStartTick.TryGetValue(message.Id, out var start)
                ? Math.Max(0, (_thinkingEndTick.GetValueOrDefault(message.Id, Environment.TickCount64) - start) / 1000)
                : (long?)null;
            if (live != null && _conversation.SpaceId == SpaceRegistry.TranslateSpaceId)
            {
                var offset = Math.Max(0, live.Log.TakeWhile(stage => stage.Timestamp <= message.CreatedAt).Count() - 1);
                live = live with { Log = live.Log.Skip(offset).ToArray() };
            }
            progress = _stoppedResponses.Contains(message.Id) ? default :
                ChatProgressText.ForMessage(message, live, isStreaming, elapsed);
            if (isStreaming && _liveBudget is { } meter && meter.Reply == message.Id)
                progress = progress with { Usage = meter.Clock.Usage };
            if (isStreaming && _liveAssistantUpdates is { } currentUpdates && currentUpdates.Generation == _originalPresentationGeneration &&
                currentUpdates.Batch.MessageId == message.Id &&
                _progressOperations.TryGetValue(message.Id, out var ownerId) && currentUpdates.Batch.OperationId == ownerId)
                progress = progress with { Updates = currentUpdates.Batch };
        }
        return new ChatSceneMessage(
            message.Id,
            message.Role,
            display ?? string.Empty,
            message.AgentName ?? "Haven",
            _streamingMessages.Contains(message.Id),
            progress,
            _recoveredTools.For(message),
            MessageModelLabel(message.ModelName))
        {
            InlineChips = display == message.Content ? ChatInlineInput.Read(message) : [],
            AllowsSingleModelRetry = message.Role == MessageRole.Assistant && _conversation.Mode != HavenMode.Tasks &&
                ChatTranscriptMetadata.AllowsSingleModelRetry(message),
            TerminalStatus = HavenOS.Apps.Spaces.Chat.ChatSpaceProjection.ReadResponseProgressLabel(message) ??
                (_stoppedResponses.Contains(message.Id) ? "Response stopped" : null),
            ProgressOwner = progress.Steps is { Count: > 0 } || progress.Updates is not null
                ? DisplayedProgressOwner(message) : null
        };
    }

    private (Guid Conversation, Guid? Branch, long Generation)? DisplayedProgressOwner(ChatMessage message)
    {
        if (message.Role != MessageRole.Assistant || message.Id == Guid.Empty ||
            message.ConversationId == Guid.Empty || message.ConversationId != _conversation.Id) return null;
        var generation = _originalPresentationGeneration;
        if (!UsesSharedPersistedChatSnapshot(_conversation) || _unpublishedFreshChat.ContainsKey(message.ConversationId))
            return (message.ConversationId, null, generation);

        // Use only the branch already published for this page. A missing
        // receipt leaves the public summary visible without a reusable toggle.
        lock (_originalDraftGate)
            return _originalDraftBranches.TryGetValue(message.ConversationId, out var branch) && branch != Guid.Empty
                ? (message.ConversationId, branch, generation) : null;
    }

    private string? MessageModelLabel(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var label = _admittedCatalogue.FirstOrDefault(model => model.Name.Equals(name, StringComparison.Ordinal))?.Label;
        if (!string.IsNullOrWhiteSpace(label) && label != name) return label;
        // Never substitute the currently selected model for an earlier turn.
        return name.StartsWith("dulche-local:", StringComparison.Ordinal) || Guid.TryParse(name, out _) ? null : name;
    }

    private void RefreshGeneratedContent(ChatMessage message)
    {
        DemandOriginalChatCurrent();
        if (_conversation.SpaceId == SpaceRegistry.TranslateSpaceId) return;
        var directive = GenUiChatDirectiveParser.Parse(message.Content);
        RefreshGeneratedContent(message, directive);
    }

    private void RefreshGeneratedContent(ChatMessage message, GenUiChatDirectiveParseResult directive)
    {
        DemandOriginalChatCurrent();
        var generated = new List<HavenElement>();
        var streaming = _streamingMessages.Contains(message.Id);
        if (streaming && directive.Requests.Count == 0 && !directive.HasDirective && ShouldExpectGeneratedSurface(message))
        {
            var preview = new Text { Content = "Preparing interactive content…" };
            preview.SetValue(HavenProperties.Foreground, "TextSecondary");
            generated.Add(preview);
        }
        var needsRecovery = false;
        for (var surfaceIndex = 0; surfaceIndex < directive.Requests.Count; surfaceIndex++)
        {
            try
            {
                var surface = GetOrCreateGeneratedSurface(message, surfaceIndex, directive.Requests[surfaceIndex]);
                generated.Add(surface.Root);
                if (!streaming && surface.Document is { } document && GenUiDocumentQualityValidator.Validate(document).Count > 0)
                    needsRecovery = true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                RetainHandledOriginalChatCause(exception);
                needsRecovery = true;
            }
        }
        RemoveGeneratedSurfacesAfter(message.Id, directive.Requests.Count);
        if (!streaming && (needsRecovery || !string.IsNullOrWhiteSpace(directive.Error)))
        {
            // A partial stream is normal. Once it settles, leave successful
            // sibling surfaces and ordinary text usable without exposing
            // parsing details, component IDs or transport fragments in Chat.
            var warning = new Text { Content = generated.Count == 0 ?
                "The interactive part couldn’t open. You can still reply below." :
                "Some controls couldn’t open. You can still use the rest of this reply." };
            warning.SetValue(HavenProperties.Foreground, "TextSecondary");
            warning.SetValue(HavenProperties.FontSize, 13d);
            generated.Add(warning);
            if (!_conversation.IsTemporary && _conversation.Mode != HavenMode.Tasks && _conversationProduction is not null)
                generated.Add(ChatGeneratedContentRecovery.CreateRetryButton(
                    () => _ = RegenerateResponseAsync(message, ResponseRegenerationMode.NewBranch)));
        }
        if (generated.Count == 0) _scene.ClearGeneratedContent(message.Id);
        else _scene.SetGeneratedContent(message.Id, generated);
    }

    private ChatGenUiSurfaceMount GetOrCreateGeneratedSurface(ChatMessage message, int surfaceIndex, GenUiTemplateRequest request)
    {
        var slot = (message.Id, surfaceIndex);
        var signature = request.Signature;
        if (_generatedSurfaces.TryGetValue(slot, out var mounted)
            && _generatedSignatures.TryGetValue(slot, out var mountedSignature)
            && mountedSignature.Equals(signature, StringComparison.Ordinal))
            return mounted;

        if (_generatedSurfaces.Remove(slot, out var previousSurface)) CaptureOriginalGeneratedStop(previousSurface);
        GenUiDocument? document = null;
        var reuse = _generatedSignatures.TryGetValue(slot, out var previousSignature)
                    && previousSignature.Equals(signature, StringComparison.Ordinal)
                    && _generatedInstanceIds.TryGetValue(slot, out var existingInstanceId)
                    && (document = _genUiInstances.TryGet(existingInstanceId)) is not null;

        var appKey = _modeDefinition?.Key ?? (_isTaskMode ? "tasks" : "chat");
        GenUiGenerationPlan? plan = null;
        GenUiGenerationSpecification? specification = null;
        if (!reuse)
        {
            if (_generatedInstanceIds.Remove(slot, out var obsoleteInstance))
                QueueOriginalGeneratedStoreRemoval(previousSurface, obsoleteInstance);
            document = CreateGeneratedDocument(request, appKey);
            if (!string.IsNullOrWhiteSpace(request.AccentKey)) document = document with { AccentKey = request.AccentKey };
            plan = new GenUiGenerationPlan(
                Intent: $"Render {request.TemplateKey} interactive content for chat message {message.Id:N}",
                AppKey: appKey,
                TemplateKey: request.TemplateKey);
            specification = GenUiGenerationPipeline.CreateSpecification(plan, document);
        }

        var rendering = specification?.Definition.Rendering ?? GenUiRenderingLayerSelector.Select(document!);
        var originalTarget = CaptureOriginalConversationTarget();
        var surface = ChatGenUiSurfaceMount.Create(rendering, _genUiRouter, _genUiInstances, _genUiNativeResolver,
            acquired =>
            {
                _originalGeneratedMounts.Add(acquired); // Before child construction, setters, registration or Present.
                if (_originalWork.IsRetiring) CaptureOriginalGeneratedStop(acquired);
            },
            () => !_disposed && !_originalWork.IsRetiring && _conversation.Id == originalTarget.ConversationId &&
                _originalPresentationGeneration == originalTarget.Generation);
        _originalGeneratedInstanceIds.Add(document!.Origin.InstanceId);
        if (reuse)
        {
            surface.PresentExisting(document!);
        }
        else
        {
            var pipeline = GenUiGenerationPipeline.Execute(
                plan!, specification!, surface.Present,
                definition => GenUiGenerationPipeline.InspectRegisteredRuntime(definition, _genUiInstances));
            document = pipeline.Definition.Document;
        }
        _generatedSurfaces[slot] = surface;
        _generatedInstanceIds[slot] = document!.Origin.InstanceId;
        _generatedSignatures[slot] = signature;
        if (request.TemplateKey == "choice-prompt")
        {
            var origin = document.Origin;
            var labels = request.Inputs["options"].EnumerateArray().Select(option => option.GetString()!).ToArray();
            surface.OnActionCompleted((_, result) =>
            {
                if (_disposed || _originalWork.IsRetiring || _safetyLocked ||
                    result.Status != GenUiActionStatus.Completed || result.ActionId != ChoicePromptTemplateRuntime.SelectAction ||
                    result.Origin != origin || origin.ThreadId != _conversation.Id ||
                    _originalPresentationGeneration != originalTarget.Generation ||
                    !_generatedSurfaces.TryGetValue(slot, out var current) || !ReferenceEquals(current, surface) ||
                    !_generatedInstanceIds.TryGetValue(slot, out var instance) || instance != origin.InstanceId ||
                    !_messages.Any(item => item.Id == message.Id && item.Role == MessageRole.Assistant)) return;
                var index = -1;
                for (var i = 0; i < labels.Length; i++)
                    if (result.ComponentId == $"choice-prompt.option.{i}") { index = i; break; }
                if (index < 0 || result.StructuredResult.ValueKind != JsonValueKind.Object ||
                    !result.StructuredResult.TryGetProperty("selection", out var selected) ||
                    selected.ValueKind != JsonValueKind.String || selected.GetString() != labels[index]) return;
                RunOriginalChatTargetNotification(() => OfferChoiceDraft(origin.InstanceId, labels[index]));
            });
        }
        return surface;
    }

    private (Guid Instance, long Revision, string Before, string After)? _lastChoiceInsertion;

    private void OfferChoiceDraft(Guid instance, string answer)
    {
        // A choice is a user edit. Preserve any text, formatting and
        // attachments already in the composer. Replacing a previous choice
        // is allowed only until another edit or conversation intervenes.
        var before = _composerInput.Text;
        if (_lastChoiceInsertion is { } last && last.Instance == instance && last.After == before &&
            last.Revision == Volatile.Read(ref _originalComposerRevision))
            before = last.Before;
        var join = before.Length == 0 || char.IsWhiteSpace(before[^1]) ? "" : " ";
        var after = before + join + answer;
        SetDraft(after);
        _lastChoiceInsertion = (instance, Volatile.Read(ref _originalComposerRevision), before, after);
    }

    private GenUiDocument CreateGeneratedDocument(GenUiTemplateRequest request, string appKey) =>
        request.TemplateKey switch
        {
            "calculator" => _calculatorTemplate.Create(_conversation.Id, appKey, request.Expression),
            "structured-form" => _structuredFormTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "choice-prompt" => _choicePromptTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "checklist" => _checklistTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "data-grid" => _dataGridTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "card-deck" => _cardDeckTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "graph" => _graphTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "task-list" => _taskListTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "dashboard" => _dashboardTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "assessment" => _assessmentTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "workflow" => _workflowTemplate.Create(_conversation.Id, appKey, request.Inputs),
            "custom" => _customTemplate.Create(_conversation.Id, appKey, request.Inputs),
            _ => throw new InvalidOperationException($"Live GenUI template '{request.TemplateKey}' has no trusted runtime.")
        };

    private void PruneGeneratedSurfaces()
    {
        var messageIds = _messages.Select(message => message.Id).ToHashSet();
        foreach (var slot in _generatedSurfaces.Keys.Where(slot => !messageIds.Contains(slot.MessageId)).ToArray()) RemoveGeneratedSurface(slot);
    }

    private void RemoveGeneratedSurfacesAfter(Guid messageId, int keepCount)
    {
        foreach (var slot in _generatedSurfaces.Keys.Where(slot => slot.MessageId == messageId && slot.SurfaceIndex >= keepCount).ToArray())
            RemoveGeneratedSurface(slot);
    }

    private void RemoveGeneratedSurface((Guid MessageId, int SurfaceIndex) slot)
    {
        if (_generatedSurfaces.Remove(slot, out var surface)) CaptureOriginalGeneratedStop(surface);
        if (_generatedInstanceIds.Remove(slot, out var instanceId)) QueueOriginalGeneratedStoreRemoval(surface, instanceId);
        _generatedSignatures.Remove(slot);
    }

    private void CaptureOriginalGeneratedStop(ChatGenUiSurfaceMount surface)
    {
        try { surface.RequestRetirement(); }
        catch (Exception cause) { AddOriginalGeneratedCause(_originalGeneratedStopCauses, cause); }
        try
        {
            var actual = surface.OriginalClose ?? throw new InvalidOperationException("The acquired generated mount did not publish its original close.");
            _originalGeneratedCloses.TryAdd(surface, actual);
        }
        catch (Exception cause) { AddOriginalGeneratedCause(_originalGeneratedStopCauses, cause); }
    }

    private void QueueOriginalGeneratedStoreRemoval(ChatGenUiSurfaceMount? surface, Guid instanceId)
    {
        _originalGeneratedInstanceIds.Add(instanceId);
        if (surface is null || !_originalGeneratedCloses.TryGetValue(surface, out var actualClose) || _originalWork.IsRetiring)
            return; // The permanent cleanup retains this exact owned instance; no missing-close inference.
        _ = _originalWork.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => !_disposed);
            await original.AwaitAsync(actualClose);
            original.DemandPublication();
            var actualDispatcher = Dispatcher.UIThread.InvokeAsync(() => _originalWork.RunSynchronous(callback =>
            {
                callback.BindPublicationGuard(() => original.IsPublicationCurrent);
                callback.DemandPublication(); original.DemandPublication();
                _genUiInstances.Remove(instanceId); // Exact old instance only, after SAME successful mount close.
                _originalGeneratedInstanceIds.Remove(instanceId);
                if (actualClose.IsCompletedSuccessfully)
                {
                    _originalGeneratedMounts.Remove(surface);
                    _originalGeneratedCloses.Remove(surface);
                }
                original.DemandPublication(); callback.DemandPublication();
            })).GetTask();
            await original.AwaitAsync(actualDispatcher);
        });
    }

    private static void AddOriginalGeneratedCause(List<Exception> causes, Exception actual)
    { if (!causes.Any(cause => ReferenceEquals(cause, actual))) causes.Add(actual); }
    private static void CaptureOriginalGeneratedCauses(List<Exception> causes, Task? actual, Exception observed)
    {
        if (actual?.Exception is { InnerExceptions.Count: > 0 } group)
            foreach (var direct in group.InnerExceptions) AddOriginalGeneratedCause(causes, direct);
        else AddOriginalGeneratedCause(causes, observed);
    }

    private void ClearGeneratedSurfaces()
    {
        foreach (var slot in _generatedSurfaces.Keys.ToArray()) RemoveGeneratedSurface(slot);
        _generatedInstanceIds.Clear();
        _generatedSignatures.Clear();
    }

    private bool ShouldExpectGeneratedSurface(ChatMessage assistantMessage)
    {
        var responseMode = _chatGenerativeUiResponseModeOverride ?? GenerativeUiResponseMode.Auto;
        if (responseMode == GenerativeUiResponseMode.AlwaysVisual) return true;
        var index = _messages.FindIndex(message => message.Id == assistantMessage.Id);
        var prompt = index > 0 ? _messages.Take(index).LastOrDefault(message => message.Role == MessageRole.User)?.Content : null;
        if (string.IsNullOrWhiteSpace(prompt)) return responseMode == GenerativeUiResponseMode.PreferVisual;
        return RequestsInteractiveResponse(prompt);
    }

    private static bool RequestsInteractiveResponse(string prompt)
    {
        string[] terms = ["ui", "visual", "visualise", "visualize", "interactive", "flashcard", "flashcards", "card deck",
            "whiteboard", "dashboard", "calculator", "data grid", "form", "quiz", "assessment", "workflow",
            "task list", "checklist", "graph", "chart", "diagram", "timeline", "table", "plot", "tracker", "kanban", "widget"];
        var words = string.Join(' ', prompt.Split([' ', '\t', '\r', '\n', '.', ',', ';', ':', '!', '?', '-', '(', ')'],
            StringSplitOptions.RemoveEmptyEntries));
        return terms.Any(term => (" " + words + " ").Contains(" " + term + " ", StringComparison.OrdinalIgnoreCase));
    }

    private void OnMessageActionRequested(object? sender, ChatMessageActionRequest request) => RunOriginalChatNotification(() => OnMessageActionRequestedOriginalBody(sender, request));

    private void OnMessageActionRequestedOriginalBody(object? sender, ChatMessageActionRequest request)
    {
        if (_originalWork.IsRetiring) return;
        _ = RunChatOriginalAsync(() => OnMessageActionRequestedOriginalBodyAsync(sender, request));
    }

    private async Task OnMessageActionRequestedOriginalBodyAsync(object? sender, ChatMessageActionRequest request)
    {
        var message = _messages.FirstOrDefault(item => item.Id == request.MessageId);
        if (message is null) return;
        if (request.Action is ChatMessageAction.Regenerate or ChatMessageAction.Branch or ChatMessageAction.Edit
            && !await AwaitChatOriginalAsync(EnsureConversationMayActAsync($"chat.message.{request.Action.ToString().ToLowerInvariant()}")))
            return;
        switch (request.Action)
        {
            case ChatMessageAction.ReadAloud:
                await ReadResponseAsync(message);
                break;
            case ChatMessageAction.Copy:
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await AwaitChatOriginalAsync(clipboard.SetTextAsync(message.Content));
                break;
            case ChatMessageAction.Delete:
                await AwaitChatOriginalAsync(DeleteMessageAsync(message));
                break;
            case ChatMessageAction.Forget:
                await AwaitChatOriginalAsync(_conversations.MarkMessagesCompactedAsync(_conversation.Id, [message.Id], RequireChatOriginal().Token));
                _messages.RemoveAll(item => item.Id == message.Id);
                RefreshMessages();
                break;
            case ChatMessageAction.Regenerate:
                // A deliberate retry is a new branch-bound attempt. The earlier answer and
                // its confirmed tool records stay on their original branch.
                await AwaitChatOriginalAsync(RegenerateResponseAsync(message, ResponseRegenerationMode.NewBranch));
                break;
            case ChatMessageAction.Sources:
                await ShowMessageSourcesOriginalBodyAsync(message);
                break;
            case ChatMessageAction.Branch:
                ShowBranchChoices(message);
                break;
            case ChatMessageAction.Edit:
                ShowEditChoices(message);
                break;
        }
    }

    private void OnMarkdownCodeActionRequested(object? sender, ChatMarkdownCodeActionRequest request) => RunOriginalChatNotification(() => OnMarkdownCodeActionRequestedOriginalBody(sender, request));

    private void OnMarkdownCodeActionRequestedOriginalBody(object? sender, ChatMarkdownCodeActionRequest request)
    {
        if (_originalWork.IsRetiring) return;
        _ = RunChatOriginalAsync(() => OnMarkdownCodeActionRequestedOriginalBodyAsync(sender, request));
    }

    private async Task OnMarkdownCodeActionRequestedOriginalBodyAsync(object? sender, ChatMarkdownCodeActionRequest request)
    {
        if (request.Request.Action == Haven.UI.Components.MarkdownCodeAction.Copy)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await AwaitChatOriginalAsync(clipboard.SetTextAsync(request.Request.Code));
            return;
        }
        var verb = request.Request.Action == Haven.UI.Components.MarkdownCodeAction.AskToRun ? "Run" : "Apply";
        var language = string.IsNullOrWhiteSpace(request.Request.Language) ? string.Empty : request.Request.Language;
        SetDraft($"{verb} this code safely and explain the result:\n```{language}\n{request.Request.Code}\n```");
    }

    private void ShowRegenerateChoices(ChatMessage message)
    {
        _scene.ShowMessageChoiceMenu(
            message.Id,
            "Re-generate response",
            [
                ("Re-generate in current chat", () => _ = RegenerateResponseAsync(message, ResponseRegenerationMode.Here)),
                ("Re-generate in branch", () => _ = RegenerateResponseAsync(message, ResponseRegenerationMode.NewBranch))
            ]);
    }

    private void ShowBranchChoices(ChatMessage message)
    {
        _scene.ShowMessageChoiceMenu(
            message.Id,
            "Branch message",
            [
                ("Branch in new chat", () => _ = BranchIntoNewChatAsync(message)),
                ("Branch in existing chat", () => _ = ShowExistingChatPickerAsync(message))
            ]);
    }

    private void ShowEditChoices(ChatMessage message)
    {
        _scene.ShowMessageChoiceMenu(
            message.Id,
            "Edit message",
            [
                ("Restart from here", () => ShowMessageEditor(message, MessageEditChoice.RestartHere)),
                ("Edit in new branch", () => ShowMessageEditor(message, MessageEditChoice.NewBranch)),
                ("Edit in memory only", () => ShowMessageEditor(message, MessageEditChoice.MemoryOnly))
            ]);
    }

    private void ShowMessageEditor(ChatMessage message, MessageEditChoice choice)
    {
        _scene.ShowTextPrompt(
            "Edit message",
            choice == MessageEditChoice.MemoryOnly ? "This edit changes only the current in-memory session." : "The conversation versioning service will preserve history semantics.",
            message.Content,
            choice == MessageEditChoice.MemoryOnly ? "Apply for this session" : "Apply edit",
            content => ApplyMessageEditAsync(message, content, choice));
    }

    private Task RegenerateResponseAsync(ChatMessage message, ResponseRegenerationMode requestedMode) =>
        AdmitOriginalSendAsync(message, requestedMode);

    private Task ApplyMessageEditAsync(ChatMessage message, string content, MessageEditChoice choice) => RunChatNestedOriginalAsync(() => ApplyMessageEditOriginalBodyAsync(message, content, choice));

    private async Task ApplyMessageEditOriginalBodyAsync(ChatMessage message, string content, MessageEditChoice choice)
    {
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.edit"))) return;
        var index = _messages.FindIndex(item => item.Id == message.Id);
        if (index < 0) return;
        if (choice == MessageEditChoice.MemoryOnly)
        {
            _messages[index] = message with { Content = content };
            RefreshMessages();
            return;
        }
        if (!MayOrganizeSavedChat("save a message edit")) return;
        try
        {
            if (message.Role == MessageRole.User)
            {
                await AwaitChatOriginalAsync(_versioning.EditUserMessageAsync(
                    _conversation.Id,
                    message.Id,
                    content,
                    choice == MessageEditChoice.NewBranch ? MessageEditMode.NewBranch : MessageEditMode.OverwriteCurrentBranch,
                    RequireChatOriginal().Token));
                var persisted = await AwaitChatOriginalAsync(_conversations.GetMessagesAsync(_conversation.Id, RequireChatOriginal().Token));
                _messages.Clear();
                _messages.AddRange(persisted);
            }
            else
            {
                var updated = message with { Content = content };
                await AwaitChatOriginalAsync(_conversations.AddMessageAsync(updated, RequireChatOriginal().Token));
                _messages[index] = updated;
                if (choice == MessageEditChoice.RestartHere && index + 1 < _messages.Count)
                    _messages.RemoveRange(index + 1, _messages.Count - index - 1);
            }
            RefreshMessages();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            RetainHandledOriginalChatCause(exception);
            SetProjectionStatus(exception.Message);
        }
    }

    private Task BranchIntoNewChatAsync(ChatMessage throughMessage,
        (Conversation Source, Guid? BranchId, long Generation, ChatMessage[] Prefix)? review = null) =>
        RunChatNestedOriginalAsync(() => BranchIntoNewChatOriginalBodyAsync(throughMessage, review));

    private async Task BranchIntoNewChatOriginalBodyAsync(ChatMessage throughMessage,
        (Conversation Source, Guid? BranchId, long Generation, ChatMessage[] Prefix)? review)
    {
        static bool SameSource(Conversation expected, Conversation actual) =>
            expected.Id == actual.Id && expected.Mode == actual.Mode && expected.Kind == actual.Kind &&
            expected.SpaceId == actual.SpaceId && expected.ContainerId == actual.ContainerId &&
            expected.LessonId == actual.LessonId && expected.Title == actual.Title &&
            expected.IsTemporary == actual.IsTemporary && expected.IsArchived == actual.IsArchived;

        if (review is { } issued && (!SameSource(issued.Source, _conversation) || issued.Generation != _originalPresentationGeneration))
        {
            SetProjectionStatus("The source conversation changed. Review the branch again.");
            return;
        }
        if (!MayOrganizeSavedChat("branch it into another chat")) return;
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.branch"))) return;
        try
        {
            if (!await AwaitChatOriginalAsync(SavePendingAttachmentDraftAsync())) return;
        }
        catch (UnauthorizedAccessException)
        {
            // A scope change can be detected by the durable draft owner before
            // the later branch review read. Keep the authority failure intact.
            if (review is not { } pending || pending.Generation == _originalPresentationGeneration &&
                SameSource(pending.Source, _conversation))
                SetProjectionStatus("The source draft could not be saved. Reload the chat and review the branch again.");
            throw;
        }
        var index = _messages.FindIndex(message => message == throughMessage);
        if (index < 0 || throughMessage.ConversationId != _conversation.Id || _isSending) return;
        var source = _conversation;
        var generation = _originalPresentationGeneration;
        var prefix = _messages.Take(index + 1).ToArray();
        if (_conversationProduction is null)
        {
            SetProjectionStatus("Branching is unavailable until the saved source records can be verified.");
            return;
        }
        var attachments = await AwaitChatOriginalAsync(_conversationProduction.GetAttachmentsAsync(source.Id, null, RequireChatOriginal().Token));
        var includedIds = prefix.Select(message => message.Id).ToHashSet();
        if (attachments.Any(item => item.MessageId is { } id && includedIds.Contains(id)))
        {
            SetProjectionStatus("This branch contains file sources. Source copying is not yet available; the original chat and draft are unchanged.");
            return;
        }
        var storedSource = await AwaitChatOriginalAsync(_conversations.GetAsync(source.Id, RequireChatOriginal().Token));
        if (storedSource is null || !SameSource(source, storedSource))
        {
            SetProjectionStatus("The saved source conversation changed. Reload it and review the branch again.");
            return;
        }
        var sourceBranch = await AwaitChatOriginalAsync(_conversationProduction.GetCurrentBranchAsync(source.Id, RequireChatOriginal().Token));
        if (review is { } branchReview && branchReview.BranchId != sourceBranch?.Id)
        {
            SetProjectionStatus("The source branch changed. Review the branch again.");
            return;
        }
        // The source snapshot has now survived the awaited file/scope/branch reads.
        // Timestamp-only updates do not change the review; its visible scope and prefix do.
        if (!SameSource(source, _conversation) || generation != _originalPresentationGeneration ||
            (review is { } confirmed && (!SameSource(confirmed.Source, _conversation) || confirmed.Generation != generation)) ||
            !prefix.SequenceEqual(_messages.Take(prefix.Length)) || _isSending)
        {
            SetProjectionStatus("The source conversation changed. Review the branch again.");
            return;
        }
        if (review is null)
        {
            var description = $"From: {source.Title}\nDestination: Branch of {source.Title}\nSame Space, group and lesson scope.\n\n{prefix.Length} included messages through the selected message. No attached file sources are recorded for these messages. No model or tool will run.\n\n";
            description += string.Join("\n", prefix.TakeLast(8).Select(item =>
                $"{item.Role}: {item.Content[..Math.Min(item.Content.Length, 100)]}{(item.Content.Length > 100 ? "…" : "")}"));
            if (prefix.Length > 8) description += $"\n({prefix.Length - 8} earlier messages also included.)";
            _scene.ShowChoicePrompt("Review new chat branch", description,
                [("Create branch", () => _ = BranchIntoNewChatAsync(throughMessage, (source, sourceBranch?.Id, generation, prefix)))]);
            return;
        }
        if (!review.Value.Prefix.SequenceEqual(prefix))
        {
            SetProjectionStatus("The included history changed. Review the branch again.");
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var branch = new Conversation(
            Guid.NewGuid(), source.Mode, source.Kind, $"Branch of {source.Title}", source.ContainerId, source.LessonId,
            false, source.IsTemporary, now, now, ParentConversationId: source.Id, SpaceId: source.SpaceId);
        var copies = prefix
            .Select((message, order) => message with { Id = Guid.NewGuid(), ConversationId = branch.Id, CreatedAt = now.AddTicks(order) })
            .ToArray();
        await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(branch, RequireChatOriginal().Token));
        foreach (var copy in copies) await AwaitChatOriginalAsync(_conversations.AddMessageAsync(copy, RequireChatOriginal().Token));
        // Use the canonical load path: it flushes the outgoing draft and transfers composer
        // ownership only after the exact snapshot is acknowledged. Manual reassignment
        // left the source draft owner and attached references behind in the new branch.
        await AwaitChatOriginalAsync(LoadConversationAsync(branch));
    }

    private Task ShowExistingChatPickerAsync(ChatMessage sourceMessage) => RunChatNestedOriginalAsync(() => ShowExistingChatPickerOriginalBodyAsync(sourceMessage));

    private async Task ShowExistingChatPickerOriginalBodyAsync(ChatMessage sourceMessage)
    {
        if (!MayOrganizeSavedChat("continue it in another chat")) return;
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.branch-existing"))) return;
        var source = _conversation;
        var recent = (await AwaitChatOriginalAsync(_conversations.GetRecentAsync(source.Mode, 50, RequireChatOriginal().Token)))
            .Where(item => IsEligibleBranchDestination(source, item))
            .Take(12)
            .ToArray();
        if (source != _conversation || !_messages.Contains(sourceMessage)) return;
        var choices = recent
            .Select<Conversation, (string Label, Action Action)>(conversation =>
                (string.IsNullOrWhiteSpace(conversation.Title) ? "Untitled chat" : conversation.Title,
                    () => _scene.ShowChoicePrompt("Continue with message text",
                        $"Destination: {conversation.Title}\n\nOnly the selected message text will be placed in an empty draft. Existing history, drafts and file sources will not be replaced. Nothing will be sent.",
                        [("Continue", () => _ = ContinueInExistingChatAsync(conversation, sourceMessage))])))
            .ToArray();
        if (choices.Length == 0)
        {
            SetProjectionStatus("No other saved chats yet.");
            return;
        }
        _scene.ShowMessageChoiceMenu(sourceMessage.Id, "Choose an existing chat", choices);
    }

    private Task ContinueInExistingChatAsync(Conversation target, ChatMessage sourceMessage) => RunChatNestedOriginalAsync(() => ContinueInExistingChatOriginalBodyAsync(target, sourceMessage));

    private async Task ContinueInExistingChatOriginalBodyAsync(Conversation target, ChatMessage sourceMessage)
    {
        var source = _conversation;
        if (!MayOrganizeSavedChat("continue it in another chat") || _isSending ||
            !IsEligibleBranchDestination(source, target) || sourceMessage.ConversationId != source.Id ||
            !_messages.Contains(sourceMessage)) return;
        if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.branch-existing"))) return;
        var currentTarget = await AwaitChatOriginalAsync(_conversations.GetAsync(target.Id, RequireChatOriginal().Token));
        if (currentTarget is null || !IsEligibleBranchDestination(source, currentTarget))
        {
            SetProjectionStatus("The destination changed or is no longer in this conversation's scope.");
            return;
        }
        if (_conversationProduction is null)
        {
            SetProjectionStatus("The destination draft cannot be verified. No text was transferred.");
            return;
        }
        var destinationBranch = await AwaitChatOriginalAsync(_conversationProduction.GetCurrentBranchAsync(currentTarget.Id, RequireChatOriginal().Token));
        var destinationDraft = await AwaitChatOriginalAsync(_conversationProduction.GetDraftAsync(currentTarget.Id, destinationBranch?.Id, RequireChatOriginal().Token));
        if (destinationDraft is not null && (!string.IsNullOrEmpty(destinationDraft.Content) ||
            !HasNoSavedBranchDraftAttachments(destinationDraft.AttachmentIdsJson)))
        {
            SetProjectionStatus("The destination already has unsent work. No text was transferred.");
            return;
        }
        if (!await AwaitChatOriginalAsync(SavePendingAttachmentDraftAsync())) return;
        if (source != _conversation || !_messages.Contains(sourceMessage) || _isSending) return;
        var composerRevision = Volatile.Read(ref _originalComposerRevision);
        await AwaitChatOriginalAsync(LoadConversationAsync(currentTarget));
        if (_conversation.Id != currentTarget.Id || OriginalDraftInputOwner.Id != currentTarget.Id ||
            Volatile.Read(ref _originalComposerRevision) != composerRevision ||
            !CanFillBranchDestinationDraft(_composerInput.Text, _pendingAttachmentIds.Count,
                _scene.HasQueuedComposerMessages || !_taskAttachments.IsEmpty))
        {
            SetProjectionStatus("The destination already has unsent work. Its draft is unchanged; the original message remains in its source chat.");
            return;
        }
        SetDraft(sourceMessage.Content);
        if (!await AwaitChatOriginalAsync(SavePendingAttachmentDraftAsync())) return;
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private Task DeleteMessageAsync(ChatMessage message) => RunChatNestedOriginalAsync(() => DeleteMessageOriginalBodyAsync(message));

    private async Task DeleteMessageOriginalBodyAsync(ChatMessage message)
    {
        try
        {
            if (!_conversation.IsTemporary)
                await AwaitChatOriginalAsync(_conversations.DeleteMessageAsync(_conversation.Id, message.Id, RequireChatOriginal().Token));
            _messages.RemoveAll(item => item.Id == message.Id);
            RefreshMessages();
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or IOException)
        {
            RetainHandledOriginalChatCause(exception);
            SetProjectionStatus(exception.Message);
        }
    }

    private void ResetToFreshConversation(HavenMode mode, Guid? containerId, Guid? lessonId, Guid? spaceId = null, string? title = null)
    {
        DemandOriginalChatCurrent();
        _sendCancellation?.Cancel();
        DemandOriginalChatCurrent();
        if (_conversation.IsTemporary) _temporaryCompactions.Remove(_conversation.Id);
        ++_originalPresentationGeneration;
        _conversation = CreateConversation(mode, containerId, lessonId, spaceId);
        if (mode == HavenMode.Study && !string.IsNullOrWhiteSpace(title))
            _conversation = _conversation with { Title = title.Trim() };
        TrackUnpublishedFreshChat(_conversation);
        // The brand-new conversation owns the composer from here; a caller that flushed an
        // outgoing snapshot commits the real outgoing/incoming ownership explicitly afterwards.
        _originalDraftInputOwner = null;
        RecordOriginalConversationTransition();
        _scene.ComposerView.Bindings.WithdrawDocument();
        _temporaryCheckpoint = null;
        _activeAgent = null;
        _activeInstructions.Clear();
        _chatOptions = null;
        _legacyTaskOrigin = null;
        _chatActionModeOverride = null;
        _chatGenerativeUiResponseModeOverride = null;
        _registeredContextOverride = null;
        _effortOverride = null;
        _attachedImages.Clear();
        _attachedContext.Clear();
        _appReferences.Clear();
        _pendingAttachmentIds.Clear();
        _persistedAttachments.Clear();
        _attachmentSourcePaths.Clear();
        _taskAttachments.Clear();
        CancelFirstDraftCheckpoint();
        _composerInput.RestoreInline([]);
        ResetDraftCatalogue();
        _messages.Clear();
        _redoMessages.Clear();
        ClearResponseFailureOriginalUi();
        _safetyLocked = false;
        _scene.SetSafetyLocked(false);
        // Reassert the model-availability dimension the safety publish just ignored.
        PublishOriginalModelGateVisual();
        _streamingMessages.Clear();
        _liveBudget = null;
        _progressOperations.Clear();
        _liveAssistantUpdates = null;
        _stoppedResponses.Clear();
        _thinkingStartTick.Clear();
        _thinkingEndTick.Clear();
        _pendingInstruction = null;
        _pendingInstructionPreservesDraft = false;
        ClearGeneratedSurfaces();
        _lastChoiceInsertion = null;
        RestoreModelAvailabilityStatus();
        RefreshAttachmentStatus();
        RefreshResponseControls();
        _ = RefreshContextEntriesAsync();
        RefreshMessages();
    }

    private Task PersistFreshConversationAsync(Conversation conversation) => RunChatNestedOriginalAsync(() => PersistFreshConversationOriginalBodyAsync(conversation));

    private async Task PersistFreshConversationOriginalBodyAsync(Conversation conversation)
    {
        try
        {
            await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(conversation, RequireChatOriginal().Token));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            RetainHandledOriginalChatCause(exception);
            await AwaitChatOriginalAsync(SetStatusAsync("The new chat could not be saved yet. It will be retried when you send a message."));
        }
    }

    private void NotifyFreshConversationReady()
    {
        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        FocusComposer();
    }

    private Guid? _toolNoticeOwner;

    private void AttachCapability(CapabilityDefinition capability)
    {
        var owner = _availableApps.FirstOrDefault(app => app.Key.Equals(capability.OwnerAppKey, StringComparison.OrdinalIgnoreCase));
        _taskAttachments.AttachCapability(capability, owner);
        RefreshAttachmentStatus();
        RememberDraftCatalogue();
        if (ActiveCapabilitiesForCurrentChat().Contains(ActiveCapability.FromDefinition(capability)))
            ShowComposerDiagnostic($"{capability.Name} added for this message.");
        else
        {
            SetProjectionStatus(EffectiveChatActionMode == ChatActionMode.AllowBasicActions
                ? $"{capability.Name} needs the full tool set. Open Permissions, then Low-risk tools."
                : $"{capability.Name} is unavailable in the current tool selection.");
            _toolNoticeOwner = capability.Id;
        }
    }

    private void RefreshAttachmentStatus() =>
        _scene.SetAttachmentChips(BuildAttachmentChips());

    /// <summary>
    /// Reloads context rows for the active conversation. Summary display uses the same
    /// applicable branch coverage as ordinary prompt assembly, never conversation ID alone.
    /// </summary>
    private Task RefreshContextEntriesAsync() => RunChatNestedOriginalAsync(() => RefreshContextEntriesOriginalBodyAsync());

    private async Task RefreshContextEntriesOriginalBodyAsync()
    {
        var target = CaptureOriginalConversationTarget();
        var conversationId = target.ConversationId;
        IReadOnlyList<ConversationContextEntry> entries = [];
        HashSet<Guid> covered = [];
        var load = ++_contextLoad;
        _contextReadout = null;
        _scene.ComposerView.Bindings.SetContextEntries("", []);
        try
        {
            if (_scene.ComposerSource.ConversationActions is NativeConversationOptions options)
                await options.ObserveApprovalOriginalAsync();
            if (target != CaptureOriginalConversationTarget()) return;
            IReadOnlyList<ConversationCompaction> active;
            if (_conversation.IsTemporary)
            {
                active = CurrentTemporaryCompactions();
                entries = active.Select(compaction => compaction.Summary).ToArray();
            }
            else
            {
                var retained = await AwaitChatOriginalAsync(_conversations.GetContextEntriesAsync(conversationId, RequireChatOriginal().Token));
                var context = _conversations is IConversationPromptContextRepository source
                    ? await AwaitChatOriginalAsync(source.GetPromptContextAsync(conversationId, RequireChatOriginal().Token))
                    : null;
                if (CurrentHostedOptions() is { } shown && context is not null && context.BranchId != shown.Branch.Id) return;
                active = context?.Compactions ?? [];
                entries = retained.Where(entry => entry.Kind != ContextEntryKind.CompactSummary)
                    .Concat(active.Select(compaction => compaction.Summary)).OrderBy(entry => entry.CreatedAt).ToArray();
            }
            covered = active.SelectMany(replacement => replacement.OriginalMessages).Select(row => row.Id).ToHashSet();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            RetainHandledOriginalChatCause(exception);
            if (load == _contextLoad && target == CaptureOriginalConversationTarget())
                SetProjectionStatus("Context entries could not be loaded: " + exception.Message);
            return;
        }
        if (load != _contextLoad || target != CaptureOriginalConversationTarget() || _disposed) return;
        PresentConversationHeader();
        _scene.SetConversationSummaries(entries);
        var mapped = entries.Select(entry => new ChatSceneContextEntry(
            entry.Id,
            ContextEntryViewModel.CategoryLabelFor(entry.Kind),
            entry.Title,
            TruncatePreview(entry.Content),
            entry.Kind != ContextEntryKind.CompactSummary)).ToArray();
        var readout = new ContextReadout(target, entries.Count,
            entries.Sum(entry => (long)ChatContextUsage.EstimateTokens(entry.Content)), covered);
        _contextReadout = entries.Count == 0 ? null : readout;
        _scene.ComposerView.Bindings.SetContextEntries(BuildContextSummaryLine(readout, null), mapped);
        if (_contextReadout is not null) await AwaitChatOriginalAsync(RefreshContextWindowAsync(readout));
    }

    /// <summary>
    /// Deletes one removable persisted context row; protected compact summaries are refused with an explanation.
    /// </summary>
    private Task RemoveContextEntryAsync(Guid entryId) => RunChatNestedOriginalAsync(() => RemoveContextEntryOriginalBodyAsync(entryId));

    private async Task RemoveContextEntryOriginalBodyAsync(Guid entryId)
    {
        if (_conversation.IsTemporary) return;
        var conversationId = _conversation.Id;
        bool removed;
        try
        {
            removed = await AwaitChatOriginalAsync(_conversations.DeleteContextEntryAsync(conversationId, entryId, RequireChatOriginal().Token));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            RetainHandledOriginalChatCause(exception);
            if (_conversation.Id == conversationId)
                SetProjectionStatus("That context entry could not be removed: " + exception.Message);
            return;
        }
        if (_conversation.Id != conversationId || _disposed) return;
        if (!removed)
        {
            var remaining = await AwaitChatOriginalAsync(_conversations.GetContextEntriesAsync(conversationId, RequireChatOriginal().Token));
            if (remaining.Any(entry => entry.Id == entryId && entry.Kind == ContextEntryKind.CompactSummary))
                SetProjectionStatus("Compact summaries cannot be removed individually.");
            else
                SetProjectionStatus("That context entry is no longer available.");
            return;
        }
        await AwaitChatOriginalAsync(RefreshContextEntriesAsync());
        SetProjectionStatus("Context entry removed from this conversation.");
    }

    // Only validated replacements on this branch can displace a source.
    // Old flags alone do not prove that an applicable summary exists.
    private sealed record ContextReadout(OriginalConversationTarget Target, int Count, long EntryTokens,
        IReadOnlySet<Guid> Covered);
    private ContextReadout? _contextReadout;
    private long _contextLoad;
    private long _readoutSelection = -1;
    private long _readoutRevision;

    private void RefreshVisibleContextWindow()
    {
        if (_contextReadout is { } readout && !_disposed && !_originalWork.IsRetiring && !_scene.ComposerView.Bindings.ContextDismissed &&
            readout.Target == CaptureOriginalConversationTarget())
            _ = RunChatNestedOriginalAsync(() => RefreshContextWindowAsync(readout));
    }

    // The branch can load before the catalogue. A later model publication
    // refreshes only the budget, without re-opening a dismissed card or
    // rebuilding the transcript. Never publish an earlier route's limit.
    private async Task RefreshContextWindowAsync(ContextReadout readout)
    {
        var selected = _selectedModel;
        var selection = _readoutSelection = _modelSelectionRevision;
        var revision = ++_readoutRevision;
        bool Current() => revision == _readoutRevision && !_disposed && ReferenceEquals(readout, _contextReadout) && !_scene.ComposerView.Bindings.ContextDismissed &&
            readout.Target == CaptureOriginalConversationTarget() && selection == _modelSelectionRevision &&
            ReferenceEquals(selected, _selectedModel);
        if (!Current()) return;
        _scene.ComposerView.Bindings.SetContextSummary(BuildContextSummaryLine(readout, null));
        if (!CanUseSelectedModel || selected?.ProviderIdentity is null || ProfileContexts is not { } profiles) return;
        try
        {
            var saved = await AwaitChatOriginalAsync(profiles.ContextLimitAsync(selected,
                _preferences.GenerationOptions.ContextLimit, RequireChatOriginal().Token));
            if (!Current() || !ReferenceEquals(profiles, ProfileContexts)) return;
            var window = ChatModelPreferences.ApplyEffort(selected, _effortOverride ?? _preferences.DefaultEffort, saved);
            _scene.ComposerView.Bindings.SetContextSummary(BuildContextSummaryLine(readout, window));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            RetainHandledOriginalChatCause(exception);
            if (Current()) _scene.ComposerView.Bindings.SetContextSummary(BuildContextSummaryLine(readout, null));
        }
    }

    private string BuildContextSummaryLine(ContextReadout readout, int? observedWindow)
    {
        var count = readout.Count;
        var caption = $"{count} context entr{(count == 1 ? "y" : "ies")}";
        if (_liveBudget is { } live && _streamingMessages.Contains(live.Reply) &&
            live.Clock.Usage is { } reading) return $"{caption} · {reading.Display}";
        long Cost(string? text) => ChatContextUsage.EstimateTokens(text);
        var tokens = _messages.Where(row => !readout.Covered.Contains(row.Id) &&
                row.Role is MessageRole.User or MessageRole.Assistant).Sum(row => 8 + Cost(row.Content)) +
            readout.EntryTokens + _activeInstructions.Sum(item => Cost(item.Instructions)) +
            _attachedContext.Values.Sum(Cost);
        if (observedWindow is null && ProfileContexts is null && _lastTurnContext is { } previous &&
            previous.Target == readout.Target && previous.Identity == _selectedModel?.ProviderIdentity)
            observedWindow = previous.Limit;
        if (observedWindow is not > 0)
        {
            // Offline catalogue placeholders do not have an admitted
            // capacity. A previous measured limit belongs to its reply only.
            var last = _messages.LastOrDefault(row => row.Role == MessageRole.Assistant &&
                _selectedModel is not null && row.ModelName == _selectedModel.Name);
            var previousLimit = last is null ? null : ChatResponseProgress.For(last).Usage?.Limit;
            return $"{caption} · estimated {tokens:N0} tokens" +
                (previousLimit is > 0 ? $" · last limit {previousLimit:N0}" : "");
        }
        var limit = observedWindow.Value;
        var percent = (int)Math.Clamp(Math.Round(tokens * 100d / limit), 0, 100);
        return $"{caption} · estimated {tokens:N0} / {limit:N0} tokens ({percent}%)";
    }

    private static string TruncatePreview(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;
        var firstLine = content.Split('\n', 2)[0].Trim();
        return firstLine.Length <= 160 ? firstLine : firstLine[..157] + "…";
    }

    private IReadOnlyList<ActiveCapability> ActiveCapabilitiesForCurrentChat() =>
        ChatToolRegisterPreview.VisibleCapabilities(_availableCapabilities, EffectiveChatActionMode);

    private string? BuildRegisteredContext(IEnumerable<string>? attachmentContext = null, string? prompt = null, bool translating = false)
    {
        var sections = new List<string>();
        if (!string.IsNullOrWhiteSpace(_registeredContextOverride)) sections.Add(_registeredContextOverride);
        if (_modeDefinition is { } mode)
        {
            sections.Add($"Active 9to1 app: {mode.Name}.\nPurpose: {mode.Description}");
            if (!string.IsNullOrWhiteSpace(mode.SystemPromptSuffix)) sections.Add(mode.SystemPromptSuffix.Trim());
        }
        if (_taskAttachments.BuildAppContext(explicitOnly: _conversation.Mode == HavenMode.Chat) is { } appContext) sections.Add(appContext);
        // Ordinary Chat uses the filtered provider offer. A raw description
        // must never reintroduce a blocked tool as a system instruction.
        if (_conversation.Mode != HavenMode.Chat && _taskAttachments.BuildCapabilityContext() is { } capabilityContext)
            sections.Add(capabilityContext);
        sections.AddRange((attachmentContext ?? _attachedContext.Values).Where(item => !string.IsNullOrWhiteSpace(item)));
        var responseMode = _chatGenerativeUiResponseModeOverride ?? GenerativeUiResponseMode.Auto;
        // Avoid sending a full catalogue of interactive schemas alongside a
        // translation or a simple text question. Keep explicit visual requests
        // and the user's visual modes on the normal trusted template path.
        if (!translating)
        {
            var rich = prompt is null || responseMode is GenerativeUiResponseMode.PreferVisual or GenerativeUiResponseMode.AlwaysVisual ||
                RequestsInteractiveResponse(prompt) || responseMode == GenerativeUiResponseMode.Auto && prompt.Length > 320;
            sections.Add(rich ? GenUiChatDirectiveParser.ModelInstructionFor(responseMode)
                : "Answer directly in text or Markdown. Keep the answer readable without interactive components.");
        }
        return sections.Count == 0 ? null : string.Join("\n\n", sections);
    }

    private void UpsertMessage(ChatMessage message)
    {
        var index = _messages.FindIndex(existing => existing.Id == message.Id);
        if (index < 0) _messages.Add(message);
        else _messages[index] = message;
    }

    private void TrySubmitPendingInstruction()
    {
        if (CanonicalPermissionWaiting is { } pausedPermission)
        {
            SetProjectionStatus(FormatCanonicalPermissionObservation(pausedPermission));
            return; // Keep the original queued draft; no automatic new canonical task.
        }
        if (_pendingInstructionPreservesDraft && _conversation.Mode == HavenMode.Tasks)
        {
            SetProjectionStatus("Same-task recovery is unavailable until the original Task/Run owner supplies a safe recovery operation. The pending recovery was not dispatched as a new task.");
            return;
        }
        if (!CanUseSelectedModel || _isSending || string.IsNullOrWhiteSpace(_pendingInstruction)) return;
        var pending = _pendingInstruction;
        if (!_pendingInstructionPreservesDraft && !string.Equals(_composerInput.Text.Trim(), pending, StringComparison.Ordinal))
        {
            _pendingInstruction = null;
            return;
        }
        var restoreDraft = _pendingInstructionPreservesDraft ? _composerInput.Text : null;
        _composerInput.Text = pending;
        _pendingInstruction = null;
        _pendingInstructionPreservesDraft = false;
        _ = SubmitCurrentInstructionAsync();
        if (restoreDraft is not null) SetDraft(restoreDraft);
    }

    private void RefreshResponseControls()
    {
        DemandOriginalChatCurrent();
        // A newly admitted conversation target withdraws the prior presentation.
        // The original remediation remains owned by its canonical continuation.
        _inlinePermissionCard.Refresh();
        if (_taskAttachments.Capabilities.Count > 0) RefreshAttachmentStatus();
        if (_toolNoticeOwner is Guid id)
        {
            var attached = _taskAttachments.Capabilities.FirstOrDefault(item => item.Id == id);
            if (attached is null || ActiveCapabilitiesForCurrentChat().Contains(ActiveCapability.FromDefinition(attached)))
                SetProjectionStatus(null);
        }
        _scene.SetResponseState(
            ActiveAgentName,
            EffectiveChatActionMode,
            _chatGenerativeUiResponseModeOverride ?? GenerativeUiResponseMode.Auto);
        DemandOriginalChatCurrent();
    }

    private void RefreshVisualState()
    {
        DemandOriginalChatCurrent();
        RetireSettledApproval();
        _scene.SetSending(_isSending || IsCompactingHere, CanUseSelectedModel);
        DemandOriginalChatCurrent();
        RefreshMessages();
        DemandOriginalChatCurrent();
    }

    /// <summary>Publishes ONLY the truthful model-backed send gate. Discovery admission uses
    /// this instead of <see cref="RefreshVisualState"/> so a held retry cannot leave an enabled
    /// Send control visible, without re-syncing the transcript for a catalog read that changed
    /// no message.</summary>
    private void PublishOriginalModelGateVisual()
    {
        DemandOriginalChatCurrent();
        _scene.SetSending(_isSending || IsCompactingHere, CanUseSelectedModel);
        // Home manages local and cloud models. Keep recovery tied to the actual
        // discovery result, regardless of the selected provider's location.
        _scene.SetManageLocalModelsVisible(_modelAvailability == ChatModelAvailability.Unavailable);
        DemandOriginalChatCurrent();
        if (_readoutSelection != _modelSelectionRevision) RefreshVisibleContextWindow();
    }

    private Task SetStatusAsync(string status) => RunChatNestedOriginalAsync(() => SetStatusOriginalBodyAsync(status));

    private async Task SetStatusOriginalBodyAsync(string status)
    {
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            DemandOriginalChatPublication();
            SetProjectionStatus(string.IsNullOrWhiteSpace(status) ? null : status);
            DemandOriginalChatPublication();
        }));
    }

    // Successful local edits have an inline representation. Forward the
    // optional receipt only to the display, never as a provider instruction.
    private void ShowComposerDiagnostic(string text)
    {
        DemandOriginalChatCurrent();
        _toolNoticeOwner = null;
        _projectionStatus = null;
        _scene.SetDiagnostic(text);
        PublishProjectionState();
    }

    private void SetProjectionStatus(string? status)
    {
        DemandOriginalChatCurrent();
        _toolNoticeOwner = null;
        _projectionStatus = string.IsNullOrWhiteSpace(status) ? null : status;
        _scene.SetStatus(_projectionStatus);
        PublishProjectionState();
    }

    private void PublishProjectionState()
    {
        DemandOriginalChatCurrent();
        PresentConversationHeader();
        // Rebuilding the projection snapshots every message on each stream delta.
        // Mark dirty and defer that work until a consumer observes the state.
        _projectionDirty = true;
        if (ProjectionStateChanged is null) return;
        RebuildProjectionState();
        ProjectionStateChanged?.Invoke(this, new ChatProjectionStateChangedEventArgs(_projectionState));
    }

    private void RebuildProjectionState()
    {
        _projectionDirty = false;
        var messages = _messages.Select(message => new ChatProjectionMessage(
            message.Id,
            message.Role,
            message.Content,
            message.AgentName,
            message.ModelName,
            _streamingMessages.Contains(message.Id),
            _recoveredTools.For(message)
                .Select(activity => new ChatProjectionToolActivity(
                    activity.Id,
                    activity.Title,
                    activity.Detail,
                    activity.Succeeded,
                    activity.Duration,
                    activity.Timestamp,
                    activity.LinesAdded,
                    activity.LinesRemoved))
                .ToImmutableArray(),
            message.CreatedAt)).ToArray();
        _projectionState = ChatProjectionState.Create(
            _conversation.Id,
            _conversation.Title,
            _modeDefinition?.Name ?? (_isTaskMode ? "Tasks" : "Chat"),
            _selectedModel?.Name,
            ActiveAgentName,
            _isSending,
            _projectionStatus,
            messages);
    }

    private static string ActionModeLabel(ChatActionMode mode) => mode switch
    {
        ChatActionMode.AllowAllActions => "Full tool set",
        ChatActionMode.JustChat => "No tools",
        _ => "Low-risk tools"
    };

    private static string VisualResponseModeLabel(GenerativeUiResponseMode mode) => mode switch
    {
        GenerativeUiResponseMode.AlwaysVisual => "Always Visual",
        GenerativeUiResponseMode.PreferVisual => "Prefer Visual",
        GenerativeUiResponseMode.PreferText => "Prefer Text",
        GenerativeUiResponseMode.AlwaysText => "Always Text",
        _ => "Auto"
    };

    private static Conversation CreateConversation(HavenMode mode, Guid? containerId = null, Guid? lessonId = null, Guid? spaceId = null)
    {
        var now = DateTimeOffset.UtcNow;
        var kind = mode switch
        {
            HavenMode.Study when lessonId is not null => ConversationKind.LessonChat,
            HavenMode.Study => ConversationKind.QuickChat,
            HavenMode.Tasks => ConversationKind.Task,
            HavenMode.Studio => ConversationKind.StudioChat,
            _ => ConversationKind.Chat
        };
        if (mode == HavenMode.Study && lessonId is null) containerId = null;
        return new Conversation(
            Guid.NewGuid(),
            mode,
            kind,
            mode == HavenMode.Study ? "New study chat" : mode == HavenMode.Tasks ? "New task" : "New chat",
            containerId,
            lessonId,
            false,
            false,
            now,
            now,
            SpaceId: spaceId);
    }

    public void Dispose() => RequestRetirement();

    private enum MessageEditChoice
    {
        RestartHere,
        NewBranch,
        MemoryOnly
    }
}

/// <summary>Exact source-returned permission and suspended Task/Run observation.
/// Display metadata has no execution, permission-response or continuation authority.</summary>
public sealed record ChatCanonicalPermissionWaitingObservation(
    Guid AssistantMessageId, RemediationRequest PermissionRequest, ProviderExecutionContext CanonicalTaskContext);
