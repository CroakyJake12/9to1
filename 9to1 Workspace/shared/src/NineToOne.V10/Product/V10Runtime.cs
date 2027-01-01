using System.Security.Cryptography;
using System.Text;
using NineToOne.V10.Contracts;
using NineToOne.V10.Development;
using NineToOne.V10.Information;
using NineToOne.V10.Intelligence;
using NineToOne.V10.Interface;
using NineToOne.V10.Platform;
using NineToOne.V10.Support;
using NineToOne.V10.Trust;

namespace NineToOne.V10.Product;

/// <summary>
/// Composition root for the six V10.1 foundations. Foundations receive only CONTRACT-CORE ports;
/// this type is the only place that constructs and connects concrete foundation implementations.
/// </summary>
public sealed class V10Runtime
{
    public const string RuntimeVersion = "10.1.0";
    public static readonly string[] AllScopes =
    [
        "use", "read", "write", "create", "delete", "search", "export", "import", "index", "observe", "act", "secret", "list", "admin"
    ];

    private static readonly string[] SeededCapabilities =
    [
        "guardian.grant", "guardian.policy", "guardian.revoke", "guardian.capability_registered", "sandbox.create", "sandbox.widen",
        "platform.app.register", "platform.app.activate", "platform.window.open", "platform.workspace.read", "platform.workspace.write", "platform.monitor",
        "platform.contextual-agent.register", "platform.contextual-agent.activate", "platform.contextual-agent.context",
        "platform.update.stage", "platform.update.apply", "platform.update.rollback", "device.discover", "device.bind",
        "resource.create", "resource.read", "resource.write", "resource.delete", "transfer.import", "transfer.export",
        "command.invoke", "comment.delete", "notification.present", "notification.action", "memory.read", "memory.write", "memory.delete",
        "memory.secret.read", "tool.discover", "tools.get_current_time", "blitz.open", "blitz.action", "deploy.apply",
        "test.external", "thread.create", "thread.manage"
    ];

    private readonly string _dataDirectory;

    private V10Runtime(string dataDirectory)
    {
        _dataDirectory = dataDirectory;
        Directory.CreateDirectory(dataDirectory);

        Audit = new AuditService(dataDirectory);
        Permissions = new PermissionAuthority(dataDirectory, Audit);
        PermissionControls = new PermissionControlService(dataDirectory, Permissions, Audit);
        EffectivePermissions = new EffectivePermissionService(dataDirectory, Permissions, Audit);
        CapturePermissions = new CapturePermissionService(dataDirectory, Permissions, Audit);
        OptionalMedia = new OptionalMediaService(dataDirectory, Permissions, Audit);
        BrowserNativeScopes = new BrowserNativeScopeService(dataDirectory, Permissions, Audit);
        Identity = new IdentityService(dataDirectory, Audit);
        Provenance = new ProvenanceService(dataDirectory, Audit);
        Vault = new SecretsVault(dataDirectory, Audit);
        DataExporter = new RegistryDataExporter(dataDirectory);
        Privacy = new PrivacyService(dataDirectory, Permissions, Audit, DataExporter);
        Resources = new ResourceRegistry(dataDirectory, Permissions, Privacy, Provenance, Audit);
        DataExporter.Registry = Resources;
        Sandbox = new SandboxService(dataDirectory, Permissions, Audit);
        Operations = new OperationRuntime(dataDirectory, Permissions, Audit);
        ActionAuthorisation = new ActionAuthorisationService(dataDirectory, Operations, Audit);
        AgentActionGateway = new AgentActionGatewayService(ActionAuthorisation);
        Operations.ConfigureActionAuthorisation(ActionAuthorisation, OperationRuntimeActionPolicy(dataDirectory));
        OrganisationActions = new OrganisationActionReviewService(dataDirectory, Permissions, Operations, Audit);
        Integrations = new IntegrationPackageService(dataDirectory, Permissions, Audit);
        IntegrationControls = new IntegrationControlService(dataDirectory, Audit);
        McpConnectors = new McpConnectorService(dataDirectory, Audit);
        var replay = new ReplayService(dataDirectory, Resources, Permissions, Audit);
        Resources.AttachReplayObserver(replay);
        Replay = replay;
        References = new ReferenceService(dataDirectory, Resources, Permissions, Provenance, Audit);
        Search = new SearchService(dataDirectory, Permissions);
        GroundedSearch = new GroundedSearchService(dataDirectory, Search, Resources, Permissions, Audit);
        Sync = new SyncCoordinator(dataDirectory);
        SyncOps = new SyncOperationService(dataDirectory, Resources, Permissions, Audit);
        AiProposals = new AiProposalService(dataDirectory, Resources, Permissions, Audit);
        ExternalEffects = new ExternalEffectService(dataDirectory, Permissions, Audit);
        ConcurrentEdits = new ConcurrentEditService(dataDirectory, Resources, Provenance, Permissions, Audit);
        Revocations = new RevocationScopeService(dataDirectory, Permissions, Audit);
        Collaboration = new CollaborationService(dataDirectory, Resources, Permissions, Audit);
        Files = new FileService(Resources, Provenance);
        Transactions = new TransactionCoordinator(dataDirectory, Permissions, Audit);
        Undo = new UndoService(dataDirectory, Resources, Permissions, Audit);
        Transfers = new TransferService(dataDirectory, Resources, Provenance, Permissions, Audit);
        TransferPayloads = new TransferPayloadService(dataDirectory, Resources, Provenance, Permissions, Audit);
        OfflinePartial = new OfflinePartialService(dataDirectory, Resources, Permissions, Audit);

        Ownership = new RuntimeOwnershipRegistry(dataDirectory);
        SectionOwnership = new SectionOwnershipService(Ownership, dataDirectory, Audit, Permissions);
        Leases = new ResourceLeaseService(dataDirectory, Audit);
        Jobs = new DurableJobService(dataDirectory, Audit, Operations);
        PlatformHost = new PlatformHost(dataDirectory, Permissions, Audit, Leases, Jobs);
        ContextualAgents = (IContextualAgentService)PlatformHost;
        Open = new ResourceOpenService(Resources, References, Files, PlatformHost, Permissions, Audit);
        Exports = new ExportContractService(dataDirectory, Resources, Audit);
        Drafts = new DraftSaveService(dataDirectory, Resources, Provenance, PlatformHost, Permissions, Audit, SyncOps);
        Hosting = new HostCompositionService(dataDirectory, PlatformHost, Permissions, Audit);
        TypedOperations = new TypedOperationService(dataDirectory, Operations, Jobs, Resources, Permissions, Audit);
        StorageExecution = new StorageExecutionService(dataDirectory, Permissions, Audit);
        LiveReferences = new LiveReferenceService(dataDirectory, Resources, Permissions, Audit);
        ReferencePlacements = new ReferencePlacementService(dataDirectory, Resources, Permissions, Audit, Undo);
        ProportionateLinks = new ProportionateLinkingService(dataDirectory, ReferencePlacements, Resources, Audit);
        InterruptionRecoveries = new InterruptionRecoveryService(dataDirectory, Resources, Operations, Audit);
        PartialResults = new PartialResultsService(dataDirectory, Operations, Audit);
        ClipboardPayloads = new ClipboardPayloadService(dataDirectory, Permissions, Audit);
        AgentContextScopes = new AgentContextScopeService(dataDirectory, Resources, Permissions, Audit);
        HavenBrowserContexts = new HavenBrowserContextService(dataDirectory, Resources, Permissions, Audit);
        CrossInterfaceOperations = new CrossInterfaceOperationService(TypedOperations, Audit);
        EditTransactions = new EditTransactionService(dataDirectory, Audit);
        DocumentModes = new DocumentModeService(dataDirectory, Permissions, Audit);
        Questions = new QuestionApprovalService(dataDirectory, Audit);
        SharingReferences = new SharingReferencesService(dataDirectory, Permissions, Audit);
        Comments = new AnchoredCommentService(dataDirectory, Resources, Permissions, Audit);
        UncertainEffects = new UncertainEffectRetryService(dataDirectory, Audit);
        PlanContinuation = new PlanContinuationService(dataDirectory, Audit);
        WorkControl = new TaskWorkControlService(dataDirectory, Audit);
        AssumptionReviews = new AssumptionReviewService(dataDirectory, Audit);
        AssumptionBank = (IAssumptionBankService)AssumptionReviews;
        ActionLogs = new ActionLogService(dataDirectory, Audit);
        Devices = new DeviceRegistry(dataDirectory, Permissions, Audit);
        DeviceScopes = new DeviceScopeService(dataDirectory, Permissions, Audit);
        ServiceHealth = new ServiceHealthMonitor(dataDirectory, Permissions, Audit);
        Signatures = new HmacSignatureService(LoadOrCreateSigningKey(dataDirectory));
        Updates = new UpdateService(dataDirectory, Signatures, Permissions, Audit);
        Aliases = new MigrationAliasRegistry(dataDirectory);
        Distributed = new DistributedExecutionService(dataDirectory);

        Themes = new ThemeEngine(dataDirectory);
        SharedInterface = new SharedInterfaceService(dataDirectory, Themes, Audit);
        Commands = new CommandRegistry(dataDirectory, Permissions, Operations, Audit);
        Accessibility = new AccessibilityService(dataDirectory);
        Notifications = new NotificationService(dataDirectory, Permissions, Operations, Audit);
        Ui = new UiRuntime(dataDirectory);
        Editor = new VisualEditorService(dataDirectory);

        Threads = new ThreadService(dataDirectory, Audit);
        Goals = new GoalService(dataDirectory, Threads);
        UserDirection = new UserDirectionService(dataDirectory, Permissions, Audit);
        SharedAgents = new SharedAgentIdentityService(dataDirectory, Identity, Permissions, Threads, Audit);
        ManualLocal = new ManualLocalCapabilityService(dataDirectory, Audit);
        TaskContinuations = new TaskContinuationService(dataDirectory, Operations, Resources, Permissions, Audit);
        HavenActiveWork = new HavenActiveWorkService(dataDirectory, Audit);
        WorkStates = new WorkStateService(dataDirectory, Audit);
        RemoteOperations = new RemoteOperationService(dataDirectory, DeviceScopes, Audit);
        FailureContracts = new FailureContractService(dataDirectory, Notifications, Audit);
        ContextCompactions = new ContextCompactionService(dataDirectory, Audit);
        LiveTime = new LiveTimeService(dataDirectory);
        TaskRegister = new DurableTaskRegister(dataDirectory, Threads, Permissions, Operations, Audit);
        Context = new ContextService(dataDirectory, TaskRegister);
        Memory = new MemoryService(dataDirectory, Permissions, Audit);
        Tools = new ToolRegistry(dataDirectory, Permissions, Operations);
        DulcheBoundary = new DulcheBoundaryService(dataDirectory, PlatformHost, Permissions, Tools, Audit);
        Compute = new ComputeService(dataDirectory);
        SubComputers = new SubComputerService(dataDirectory, Compute, Audit);
        Fluid = new FluidProfileService(dataDirectory);
        Router = new InferenceRoutePlanner(dataDirectory, Fluid);
        Residency = new ModelResidencyService(dataDirectory);
        Assistants = new AssistantAvailabilityService(dataDirectory);
        Providers = new ProviderRegistry(dataDirectory);
        Blitz = new BlitzSessionService(dataDirectory, Threads, Permissions, Operations, Audit);
        FreefallBlitz = new FreefallBlitzAdapter(Blitz);
        Training = new TrainingService(dataDirectory);
        Experiments = new ExperimentService(dataDirectory, Training, Audit);
        TrainingBoundary = new TrainingBoundaryService(dataDirectory, Training, Audit);

        Extensions = new ExtensionHost(dataDirectory, Signatures, Audit);
        Sources = new SourceWorkspace(Resources);
        Sites = new SitesService(dataDirectory, Sources);
        Data = new DataService(dataDirectory);
        Stacks = new StacksService(dataDirectory);
        Games = new GamesService(dataDirectory, Sources);
        Builds = new BuildService(dataDirectory);
        Tests = new TestService(dataDirectory);
        Deployments = new DeploymentService(dataDirectory, Permissions, [new LocalDeploymentTarget()]);
        Redactor = new SecretRedactor(Audit);
        Projects = new ProjectService(dataDirectory);
        DevelopmentContexts = new DevelopmentContextService(dataDirectory, Projects, Audit);
        DevelopmentReviews = (IDevelopmentReviewService)DevelopmentContexts;
        DevelopmentDesignInputs = (IDevelopmentDesignInputsService)DevelopmentContexts;
        OrganiseContexts = new OrganiseContextService(dataDirectory, Open, Audit);
        TaskEffects = new TaskEffectActivityService(dataDirectory, Audit);
        ScheduledWork = new ScheduledWorkService(dataDirectory, Audit);
        OrganisationAdmin = new OrganisationAdminService(dataDirectory, Audit);
        OrganisationBilling = new OrganisationBillingService(dataDirectory, Audit);
        OrganisationLifecycle = new OrganisationLifecycleService(dataDirectory, Audit);
        AccessibleManagement = new AccessibleManagementService(dataDirectory);
        DelegatedWork = new DelegatedWorkService(dataDirectory, Audit);
        DevelopmentTeam = new DevelopmentTeamService(dataDirectory, Audit);
        DevelopmentAutonomous = new DevelopmentAutonomousControlService(dataDirectory, Audit);
        DevelopmentNoAssumptions = new DevelopmentNoAssumptionsControlService(dataDirectory, Audit);
        DevelopmentSelfReflection = new DevelopmentSelfReflectionService(dataDirectory, Audit);
        DevelopmentCombinedControls = new DevelopmentCombinedControlsService();
        CreateWorkspace = new CreateCandidateService(dataDirectory, Audit);
        WorkDocumentContexts = new WorkDocumentContextService(dataDirectory, Audit);
        EditableOutputs = new EditableOutputService(dataDirectory, Audit);
        TaskInventory = new TaskInventoryService(dataDirectory, Audit);
        Diagnostics = new DiagnosticsService(dataDirectory);
        VirtualDevices = new VirtualDeviceService(dataDirectory);
        Terminal = new TerminalService(dataDirectory);
        Prototype = new PrototypeService(dataDirectory);
        FilesBrowser = new FilesBrowserService(dataDirectory);
        FilesOrganisations = new FilesOrganisationService(dataDirectory);
        FilesOrganisationTypes = new FilesOrganisationTypesService();
        FilesSheets = new FilesSheetService();
        PlannerCalendar = new PlannerCalendarService();
        PlannerTasks = new PlannerTasksService();
        PlannerRecurrence = new PlannerRecurrenceService();
        ConnectIdentities = new ConnectIdentityService();
        ConnectMail = new ConnectMailService();
        ConnectSending = new ConnectSendingService();
        ConnectMessages = new ConnectMessagesService();
        ConnectCalls = new ConnectCallsService();
        AutomationLibrary = new AutomationLibraryService();
        AutomationGraph = new AutomationGraphService();
        AutomationRuns = new AutomationRunsService();
        MapsPlaces = new MapsPlacesService();
        MapsRoutes = new MapsRoutesService();
        MapsNavigation = new MapsNavigationService();
        ProjectorGallery = new ProjectorGalleryService();
        ProjectorSessions = new ProjectorSessionsService();
        ProjectorControls = new ProjectorControlsService();
        ProjectorRecovery = new ProjectorRecoveryService();
        ProjectorLauncher = new ProjectorLauncherService();
        ProjectorLauncherLayout = new ProjectorLauncherLayoutService();
        CollectionBrowsing = new CollectionBrowsingService();
        CollectionAuthoring = new CollectionAuthoringService();
        FrameWorkspace = new FrameWorkspaceService();
        FrameTools = new FrameToolsService();
        FrameLayers = new FrameLayersService();
        FrameMasks = new FrameMasksService();
        FrameExport = new FrameExportService();
        WaveTransport = new WaveTransportService();
        WaveClipEditing = new WaveClipEditingService();
        WaveMixer = new WaveMixerService();
        WaveStemExport = new WaveStemExportService();
        MotionWorkspace = new MotionWorkspaceService();
        MotionEditing = new MotionEditingService();
        MotionProperties = new MotionPropertiesService();
        MotionRender = new MotionRenderService();
        SculptWorkspace = new SculptWorkspaceService();
        SculptEditing = new SculptEditingService();
        SculptAssets = new SculptAssetsService();
        MediaAuthoring = new MediaAuthoringService();
        SharedAuthoring = new SharedAuthoringService();
        BoardsWorkspace = new BoardsWorkspaceService();
        BoardsNavigation = new BoardsNavigationService();
        BoardsLayout = new BoardsLayoutService();
        BoardsContent = new BoardsContentService();
        BoardsInk = new BoardsInkService();
        BoardsDataLink = new BoardsDataLinkService();
        BoardsExpert = new BoardsExpertService();
        BoardsSaving = new BoardsSavingService();
        WriteWorkspace = new WriteWorkspaceService();
        WriteLayout = new WriteLayoutService();
        WriteContent = new WriteContentService();
        WriteReview = new WriteReviewService();
        WriteOutput = new WriteOutputService();
        PresentWorkspace = new PresentWorkspaceService();
        PresentCommands = new PresentCommandsService();
        PresentSlides = new PresentSlidesService();
        PresentLayouts = new PresentLayoutsService();
        PresentProperties = new PresentPropertiesService();
        PresentInsert = new PresentInsertService();
        PresentData = new PresentDataService();
        PresentSemanticInk = new PresentSemanticInkService();
        PresentTransitions = new PresentTransitionsService();
        PresentTransitionTiming = new PresentTransitionTimingService();
        PresentActions = new PresentActionsService();
        PresentActionsGraph = new PresentActionsGraphService();
        PresentActionsInspector = new PresentActionsInspectorService();
        PresentPlayback = new PresentPlaybackService();
        PresentPlaybackControls = new PresentPlaybackControlsService();
        PresentVariants = new PresentVariantsService();
        PresentVariantCompare = new PresentVariantCompareService();
        PresentVariantMerge = new PresentVariantMergeService();
        PresentOutputAccessibility = new PresentOutputAccessibilityService();
        CanvasShell = new CanvasShellService();
        CanvasTools = new CanvasToolsService();
        CanvasSettings = new CanvasSettingsService();
        CanvasDocument = new CanvasDocumentService();
        CanvasPen = new CanvasPenService();
        CanvasPenPresets = new CanvasPenPresetsService();
        CanvasInput = new CanvasInputService();
        CanvasErase = new CanvasEraseService();
        CanvasSelection = new CanvasSelectionService();
        CanvasOrganise = new CanvasOrganiseService();
        CanvasLayers = new CanvasLayersService();
        CanvasLayerEditor = new CanvasLayerEditorService();
        CanvasInsert = new CanvasInsertService();
        CanvasAgent = new CanvasAgentService();
        CanvasToolsCatalogue = new CanvasToolsCatalogueService();
        CanvasColourFill = new CanvasColourFillService();
        CanvasOutputContinuity = new CanvasOutputContinuityService();
        FlowWorkspace = new FlowWorkspaceService();
        FlowOutline = new FlowOutlineService();
        FlowInsertion = new FlowInsertionService();
        FlowReference = new FlowReferenceService();
        FlowBlocks = new FlowBlocksService();
        FlowPlacement = new FlowPlacementService();
        FlowSources = new FlowSourcesService();
        FlowReturnRefresh = new FlowReturnRefreshService();
        FlowDiscoverySharing = new FlowDiscoverySharingService();
        FlowDistribution = new FlowDistributionService();
        Decks = new DecksService();
        DecksContentReview = new DecksContentReviewService();
        DecksCollection = new DecksCollectionService();
        DecksSearch = new DecksSearchService();
        DecksSession = new DecksSessionService();
        DecksReviewStack = new DecksReviewStackService();
        DecksRating = new DecksRatingService();
        DecksEditor = new DecksEditorService();
        DecksProperties = new DecksPropertiesService();
        DecksBulk = new DecksBulkService();
        DecksResponsive = new DecksResponsiveService();
        FormsBuilder = new FormsBuilderService();
        FormsInspector = new FormsInspectorService();
        FormsContent = new FormsContentService();
        FormsFields = new FormsFieldsService();
        FormsResponses = new FormsResponsesService();
        FormsMarking = new FormsMarkingService();
        FormsLogic = new FormsLogicService();
        FormsModes = new FormsModesService();
        FormsThemePreview = new FormsThemePreviewService();
        FormsPublication = new FormsPublicationService();
        FormsRespondent = new FormsRespondentService();
        FormsResponseReview = new FormsResponseReviewService();
        FormsReleaseRetention = new FormsReleaseRetentionService();
        FormsBindings = new FormsBindingsService();
        FormsHosted = new FormsHostedService();
        FormsAccessibility = new FormsAccessibilityService();
        SharedExperiment = new SharedExperimentService();
        PlayMatch = new PlayMatchService();
        PlaySetup = new PlaySetupService();
        PlayRounds = new PlayRoundsService();
        PlayResults = new PlayResultsService();
        AiStudioNavigation = new AiStudioNavigationService();
        AiStudioConfiguration = new AiStudioConfigurationService();
        AiStudioLogic = new AiStudioLogicService();
        AiStudioPermissions = new AiStudioPermissionsService();
        AiStudioTesting = new AiStudioTestingService();
        AiStudioResources = new AiStudioResourcesService();
        StoryAuthoring = new StorySequencesAuthoringService();
        StorySteps = new StoryStepsService();
        StoryRoutes = new StoryRoutesService();
        StoryReader = new StoryReaderService();
        Train = new TrainService();
        TrainRun = new TrainRunService(Training);
        TrainReviewFeedback = new TrainReviewFeedbackService();
        VoiceVision = new VoiceVisionService(CapturePermissions);
        VoiceVisionModes = new VoiceVisionModesService();
        VoiceVisionSources = new VoiceVisionSourcesService(CapturePermissions);
        VoiceVisionContinuity = new VoiceVisionContinuityService(CapturePermissions);
        StandardCatalogue = new StandardCatalogueService();
        StandardCatalogueNavigation = new StandardCatalogueNavigationService();
        HavenHost = new HavenHostService();
        HavenTabs = new HavenTabsService();
        HavenAddressRow = new HavenAddressRowService();
        HavenBrowserContent = new HavenBrowserContentService();
        HavenBrowserTools = new HavenBrowserToolsService();
        HavenInspector = new HavenInspectorService();
        HavenNewTabSidebar = new HavenNewTabSidebarService();
        HavenExploreNewTab = new HavenExploreNewTabService();
        HavenDashboard = new HavenDashboardService();
        HavenDashboardCustomisation = new HavenDashboardCustomisationService();
        HavenBriefing = new HavenBriefingService();
        HavenAppsHubs = new HavenAppsHubsService();
        HavenLibrary = new HavenLibraryService();
        HavenHostMenus = new HavenHostMenusService();
        SpacesExperience = new SpacesExperienceService();
        SpacesCoreChat = new SpacesCoreChatService();
        SpacesChatTemporary = new SpacesChatTemporaryService();
        SpacesAgentWorkspace = new SpacesAgentWorkspaceService();
        SpacesAssistant = new SpacesAssistantService();
        SpacesTeamVisibility = new SpacesTeamVisibilityService();
        SpacesStudy = new SpacesStudyService();
        SpacesStudyAssessment = new SpacesStudyAssessmentService();
    }

    public string DataDirectory => _dataDirectory;
    public IAuditService Audit { get; }
    public IPermissionAuthority Permissions { get; }
    public IPermissionsTrustService PermissionsTrust => (IPermissionsTrustService)Permissions;
    public IPermissionControlService PermissionControls { get; }
    public IEffectivePermissionService EffectivePermissions { get; }
    public ICapturePermissionService CapturePermissions { get; }
    public IOptionalMediaService OptionalMedia { get; }
    public IBrowserNativeScopeService BrowserNativeScopes { get; }
    public IIdentityService Identity { get; }
    public IProvenanceService Provenance { get; }
    public ISecretsVault Vault { get; }
    public RegistryDataExporter DataExporter { get; }
    public PrivacyService Privacy { get; }
    public IPrivacyPersonalDataService PrivacyPersonalData => (IPrivacyPersonalDataService)Privacy;
    public ResourceRegistry Resources { get; }
    public IReferenceService References { get; }
    public IReplayService Replay { get; }
    public ISandboxService Sandbox { get; }
    public ISandboxExecutionSettingsService SandboxSettings => (ISandboxExecutionSettingsService)Sandbox;
    public IOperationRuntime Operations { get; }
    public IActionAuthorisationService ActionAuthorisation { get; }
    public IAgentActionGateway AgentActionGateway { get; }
    public IOrganisationActionReviewService OrganisationActions { get; }
    public IIntegrationPackageService Integrations { get; }
    public IIntegrationControlService IntegrationControls { get; }
    public IMcpConnectorService McpConnectors { get; }
    public ISearchService Search { get; }
    public IGroundedSearchService GroundedSearch { get; }
    public SyncCoordinator Sync { get; }
    public ISyncOperationService SyncOps { get; }
    public IAiProposalService AiProposals { get; }
    public IExternalEffectService ExternalEffects { get; }
    public IConcurrentEditService ConcurrentEdits { get; }
    public IRevocationScopeService Revocations { get; }
    public ICollaborationService Collaboration { get; }
    public FileService Files { get; }
    public IResourceOpenService Open { get; }
    public IExportService Exports { get; }
    public IDraftSaveService Drafts { get; }
    public IHostCompositionService Hosting { get; }
    public ITransactionCoordinator Transactions { get; }
    public IUndoService Undo { get; }
    public ITransferService Transfers { get; }
    public ITransferPayloadService TransferPayloads { get; }
    public IOfflinePartialService OfflinePartial { get; }
    public IRuntimeOwnershipRegistry Ownership { get; }
    public ISectionOwnershipService SectionOwnership { get; }
    public IPlatformHost PlatformHost { get; }
    public IContextualAgentService ContextualAgents { get; }
    public IResourceLeaseService Leases { get; }
    public IDurableJobService Jobs { get; }
    public ITypedOperationService TypedOperations { get; }
    public IStorageExecutionService StorageExecution { get; }
    public ILiveReferenceService LiveReferences { get; }
    public IReferencePlacementService ReferencePlacements { get; }
    public IProportionateLinkingService ProportionateLinks { get; }
    public IInterruptionRecoveryService InterruptionRecoveries { get; }
    public IPartialResultsService PartialResults { get; }
    public IClipboardPayloadService ClipboardPayloads { get; }
    public IAgentContextScopeService AgentContextScopes { get; }
    public IHavenBrowserContextService HavenBrowserContexts { get; }
    public ICrossInterfaceOperationService CrossInterfaceOperations { get; }
    public IEditTransactionService EditTransactions { get; }
    public IDocumentModeService DocumentModes { get; }
    public IQuestionApprovalService Questions { get; }
    public ISharingReferencesService SharingReferences { get; }
    public IAnchoredCommentService Comments { get; }
    public IUncertainEffectRetryService UncertainEffects { get; }
    public IPlanContinuationService PlanContinuation { get; }
    public ITaskWorkControlService WorkControl { get; }
    public IAssumptionReviewService AssumptionReviews { get; }
    public IAssumptionBankService AssumptionBank { get; }
    public IActionLogService ActionLogs { get; }
    public IDeviceRegistry Devices { get; }
    public IDeviceScopeService DeviceScopes { get; }
    public IServiceHealthMonitor ServiceHealth { get; }
    public HmacSignatureService Signatures { get; }
    public IUpdateService Updates { get; }
    public IMigrationAliasRegistry Aliases { get; }
    public IDistributedExecutionService Distributed { get; }
    public IThemeEngine Themes { get; }
    public ISharedInterfaceService SharedInterface { get; }
    public ICommandRegistry Commands { get; }
    public IAccessibilityService Accessibility { get; }
    public INotificationService Notifications { get; }
    public IUiRuntime Ui { get; }
    public IVisualEditorService Editor { get; }
    public IThreadService Threads { get; }
    public IGoalService Goals { get; }
    public IUserDirectionService UserDirection { get; }
    public ISharedAgentIdentityService SharedAgents { get; }
    public IManualLocalCapabilityService ManualLocal { get; }
    public ITaskContinuationService TaskContinuations { get; }
    public IHavenActiveWorkService HavenActiveWork { get; }
    public IWorkStateService WorkStates { get; }
    public IRemoteOperationService RemoteOperations { get; }
    public IFailureContractService FailureContracts { get; }
    public IContextCompactionService ContextCompactions { get; }
    public ILiveTimeService LiveTime { get; }
    public IDurableTaskRegister TaskRegister { get; }
    public IContextService Context { get; }
    public IMemoryService Memory { get; }
    public IToolRegistry Tools { get; }
    public IDulcheBoundaryService DulcheBoundary { get; }
    public IComputeService Compute { get; }
    public ISubComputerService SubComputers { get; }
    public IFluidProfileService Fluid { get; }
    public IInferenceRoutePlanner Router { get; }
    public IModelResidencyService Residency { get; }
    public IAssistantAvailabilityService Assistants { get; }
    public IProviderRegistry Providers { get; }
    public IBlitzSessionService Blitz { get; }
    public IFreefallBlitzAdapter FreefallBlitz { get; }
    public ITrainingService Training { get; }
    public IExperimentService Experiments { get; }
    public ITrainingBoundaryService TrainingBoundary { get; }
    public IExtensionHost Extensions { get; }
    public ISourceWorkspace Sources { get; }
    public ISitesService Sites { get; }
    public IDataService Data { get; }
    public IStacksService Stacks { get; }
    public IGamesService Games { get; }
    public ICodeWorkspaceService CodeWorkspace => (ICodeWorkspaceService)Sources;
    public IBuildService Builds { get; }
    public ITestService Tests { get; }
    public IDeploymentService Deployments { get; }
    public ISecretRedactor Redactor { get; }
    public IProjectService Projects { get; }
    public IBuildWorkspaceService BuildWorkspace => (IBuildWorkspaceService)Projects;
    public IBuildReviewPresentationService BuildReviewPresentation => (IBuildReviewPresentationService)Projects;
    public IBuildStartExperienceService BuildStartExperience => (IBuildStartExperienceService)Projects;
    public IBuildSetupFlowService BuildSetupFlow => (IBuildSetupFlowService)Projects;
    public IDevelopmentContextService DevelopmentContexts { get; }
    public IDevelopmentReviewService DevelopmentReviews { get; }
    public IDevelopmentDesignInputsService DevelopmentDesignInputs { get; }
    public IOrganiseContextService OrganiseContexts { get; }
    public ITaskEffectActivityService TaskEffects { get; }
    public IScheduledWorkService ScheduledWork { get; }
    public IOrganisationAdminService OrganisationAdmin { get; }
    public IOrganisationBillingService OrganisationBilling { get; }
    public IOrganisationLifecycleService OrganisationLifecycle { get; }
    public IAccessibleManagementService AccessibleManagement { get; }
    public IOrganisationRolesPoliciesService OrganisationRolesPolicies => (IOrganisationRolesPoliciesService)OrganisationAdmin;
    public IOrganisationPolicyDeliveryService OrganisationPolicyDelivery => (IOrganisationPolicyDeliveryService)OrganisationAdmin;
    public IOrganisationSharedServicesService OrganisationSharedServices => (IOrganisationSharedServicesService)OrganisationAdmin;
    public IDelegatedWorkService DelegatedWork { get; }
    public IDevelopmentTeamService DevelopmentTeam { get; }
    public IDevelopmentAutonomousControlService DevelopmentAutonomous { get; }
    public IDevelopmentNoAssumptionsControlService DevelopmentNoAssumptions { get; }
    public IDevelopmentSelfReflectionService DevelopmentSelfReflection { get; }
    public IDevelopmentCombinedControlsService DevelopmentCombinedControls { get; }
    public ICreateCandidateService CreateWorkspace { get; }
    public IWorkDocumentContextService WorkDocumentContexts { get; }
    public IEditableOutputService EditableOutputs { get; }
    public ITaskInventoryService TaskInventory { get; }
    public IDiagnosticsService Diagnostics { get; }
    public IVirtualDeviceService VirtualDevices { get; }
    public ITerminalService Terminal { get; }
    public IPrototypeService Prototype { get; }
    public IFilesBrowserService FilesBrowser { get; }
    public IFilesOrganisationService FilesOrganisations { get; }
    public IFilesOrganisationTypesService FilesOrganisationTypes { get; }
    public IFilesSheetService FilesSheets { get; }
    public IPlannerCalendarService PlannerCalendar { get; }
    public IPlannerTasksService PlannerTasks { get; }
    public IPlannerRecurrenceService PlannerRecurrence { get; }
    public IConnectIdentityService ConnectIdentities { get; }
    public IConnectMailService ConnectMail { get; }
    public IConnectSendingService ConnectSending { get; }
    public IConnectMessagesService ConnectMessages { get; }
    public IConnectCallsService ConnectCalls { get; }
    public IAutomationLibraryService AutomationLibrary { get; }
    public IAutomationGraphService AutomationGraph { get; }
    public IAutomationRunsService AutomationRuns { get; }
    public IMapsPlacesService MapsPlaces { get; }
    public IMapsRoutesService MapsRoutes { get; }
    public IMapsNavigationService MapsNavigation { get; }
    public IProjectorGalleryService ProjectorGallery { get; }
    public IProjectorSessionsService ProjectorSessions { get; }
    public IProjectorControlsService ProjectorControls { get; }
    public IProjectorRecoveryService ProjectorRecovery { get; }
    public IProjectorLauncherService ProjectorLauncher { get; }
    public IProjectorLauncherLayoutService ProjectorLauncherLayout { get; }
    public ICollectionBrowsingService CollectionBrowsing { get; }
    public ICollectionAuthoringService CollectionAuthoring { get; }
    public IFrameWorkspaceService FrameWorkspace { get; }
    public IFrameToolsService FrameTools { get; }
    public IFrameLayersService FrameLayers { get; }
    public IFrameMasksService FrameMasks { get; }
    public IFrameExportService FrameExport { get; }
    public IWaveTransportService WaveTransport { get; }
    public IWaveClipEditingService WaveClipEditing { get; }
    public IWaveMixerService WaveMixer { get; }
    public IWaveStemExportService WaveStemExport { get; }
    public IMotionWorkspaceService MotionWorkspace { get; }
    public IMotionEditingService MotionEditing { get; }
    public IMotionPropertiesService MotionProperties { get; }
    public IMotionRenderService MotionRender { get; }
    public ISculptWorkspaceService SculptWorkspace { get; }
    public ISculptEditingService SculptEditing { get; }
    public ISculptAssetsService SculptAssets { get; }
    public IMediaAuthoringService MediaAuthoring { get; }
    public ISharedAuthoringService SharedAuthoring { get; }
    public IBoardsWorkspaceService BoardsWorkspace { get; }
    public IBoardsNavigationService BoardsNavigation { get; }
    public IBoardsLayoutService BoardsLayout { get; }
    public IBoardsContentService BoardsContent { get; }
    public IBoardsInkService BoardsInk { get; }
    public IBoardsDataLinkService BoardsDataLink { get; }
    public IBoardsExpertService BoardsExpert { get; }
    public IBoardsSavingService BoardsSaving { get; }
    public IWriteWorkspaceService WriteWorkspace { get; }
    public IWriteLayoutService WriteLayout { get; }
    public IWriteContentService WriteContent { get; }
    public IWriteReviewService WriteReview { get; }
    public IWriteOutputService WriteOutput { get; }
    public IPresentWorkspaceService PresentWorkspace { get; }
    public IPresentCommandsService PresentCommands { get; }
    public IPresentSlidesService PresentSlides { get; }
    public IPresentLayoutsService PresentLayouts { get; }
    public IPresentPropertiesService PresentProperties { get; }
    public IPresentInsertService PresentInsert { get; }
    public IPresentDataService PresentData { get; }
    public IPresentSemanticInkService PresentSemanticInk { get; }
    public IPresentTransitionsService PresentTransitions { get; }
    public IPresentTransitionTimingService PresentTransitionTiming { get; }
    public IPresentActionsService PresentActions { get; }
    public IPresentActionsGraphService PresentActionsGraph { get; }
    public IPresentActionsInspectorService PresentActionsInspector { get; }
    public IPresentPlaybackService PresentPlayback { get; }
    public IPresentPlaybackControlsService PresentPlaybackControls { get; }
    public IPresentVariantsService PresentVariants { get; }
    public IPresentVariantCompareService PresentVariantCompare { get; }
    public IPresentVariantMergeService PresentVariantMerge { get; }
    public IPresentOutputAccessibilityService PresentOutputAccessibility { get; }
    public ICanvasShellService CanvasShell { get; }
    public ICanvasToolsService CanvasTools { get; }
    public ICanvasSettingsService CanvasSettings { get; }
    public ICanvasDocumentService CanvasDocument { get; }
    public ICanvasPenService CanvasPen { get; }
    public ICanvasPenPresetsService CanvasPenPresets { get; }
    public ICanvasInputService CanvasInput { get; }
    public ICanvasEraseService CanvasErase { get; }
    public ICanvasSelectionService CanvasSelection { get; }
    public ICanvasOrganiseService CanvasOrganise { get; }
    public ICanvasLayersService CanvasLayers { get; }
    public ICanvasLayerEditorService CanvasLayerEditor { get; }
    public ICanvasInsertService CanvasInsert { get; }
    public ICanvasAgentService CanvasAgent { get; }
    public ICanvasToolsCatalogueService CanvasToolsCatalogue { get; }
    public ICanvasColourFillService CanvasColourFill { get; }
    public ICanvasOutputContinuityService CanvasOutputContinuity { get; }
    public IFlowWorkspaceService FlowWorkspace { get; }
    public IFlowOutlineService FlowOutline { get; }
    public IFlowInsertionService FlowInsertion { get; }
    public IFlowReferenceService FlowReference { get; }
    public IFlowBlocksService FlowBlocks { get; }
    public IFlowPlacementService FlowPlacement { get; }
    public IFlowSourcesService FlowSources { get; }
    public IFlowReturnRefreshService FlowReturnRefresh { get; }
    public IFlowDiscoverySharingService FlowDiscoverySharing { get; }
    public IFlowDistributionService FlowDistribution { get; }
    public IDecksService Decks { get; }
    public IDecksContentReviewService DecksContentReview { get; }
    public IDecksCollectionService DecksCollection { get; }
    public IDecksSearchService DecksSearch { get; }
    public IDecksSessionService DecksSession { get; }
    public IDecksReviewStackService DecksReviewStack { get; }
    public IDecksRatingService DecksRating { get; }
    public IDecksEditorService DecksEditor { get; }
    public IDecksPropertiesService DecksProperties { get; }
    public IDecksBulkService DecksBulk { get; }
    public IDecksResponsiveService DecksResponsive { get; }
    public IFormsBuilderService FormsBuilder { get; }
    public IFormsInspectorService FormsInspector { get; }
    public IFormsContentService FormsContent { get; }
    public IFormsFieldsService FormsFields { get; }
    public IFormsResponsesService FormsResponses { get; }
    public IFormsMarkingService FormsMarking { get; }
    public IFormsLogicService FormsLogic { get; }
    public IFormsModesService FormsModes { get; }
    public IFormsThemePreviewService FormsThemePreview { get; }
    public IFormsPublicationService FormsPublication { get; }
    public IFormsRespondentService FormsRespondent { get; }
    public IFormsResponseReviewService FormsResponseReview { get; }
    public IFormsRetentionService FormsReleaseRetention { get; }
    public IFormsBindingsService FormsBindings { get; }
    public IFormsHostedService FormsHosted { get; }
    public IFormsAccessibilityService FormsAccessibility { get; }
    public ISharedExperimentService SharedExperiment { get; }
    public IPlayMatchService PlayMatch { get; }
    public IPlaySetupService PlaySetup { get; }
    public IPlayRoundsService PlayRounds { get; }
    public IPlayResultsService PlayResults { get; }
    public IAiStudioNavigationService AiStudioNavigation { get; }
    public IAiStudioConfigurationService AiStudioConfiguration { get; }
    public IAiStudioLogicService AiStudioLogic { get; }
    public IAiStudioPermissionsService AiStudioPermissions { get; }
    public IAiStudioTestingService AiStudioTesting { get; }
    public IAiStudioResourcesService AiStudioResources { get; }
    public IStorySequencesAuthoringService StoryAuthoring { get; }
    public IStoryStepsService StorySteps { get; }
    public IStoryRoutesService StoryRoutes { get; }
    public IStoryReaderService StoryReader { get; }
    public ITrainService Train { get; }
    public ITrainRunService TrainRun { get; }
    public ITrainReviewFeedbackService TrainReviewFeedback { get; }
    public IVoiceVisionService VoiceVision { get; }
    public IVoiceVisionModesService VoiceVisionModes { get; }
    public IVoiceVisionSourcesService VoiceVisionSources { get; }
    public IVoiceVisionContinuityService VoiceVisionContinuity { get; }
    public IStandardCatalogueService StandardCatalogue { get; }
    public IStandardCatalogueNavigationService StandardCatalogueNavigation { get; }
    public IHavenHostService HavenHost { get; }
    public IHavenTabsService HavenTabs { get; }
    public IHavenAddressRowService HavenAddressRow { get; }
    public IHavenBrowserContentService HavenBrowserContent { get; }
    public IHavenBrowserToolsService HavenBrowserTools { get; }
    public IHavenInspectorService HavenInspector { get; }
    public IHavenNewTabSidebarService HavenNewTabSidebar { get; }
    public IHavenExploreNewTabService HavenExploreNewTab { get; }
    public IHavenDashboardService HavenDashboard { get; }
    public IHavenDashboardCustomisationService HavenDashboardCustomisation { get; }
    public IHavenBriefingService HavenBriefing { get; }
    public IHavenAppsHubsService HavenAppsHubs { get; }
    public IHavenLibraryService HavenLibrary { get; }
    public IHavenHostMenusService HavenHostMenus { get; }
    public ISpacesExperienceService SpacesExperience { get; }
    public ISpacesCoreChatService SpacesCoreChat { get; }
    public ISpacesChatTemporaryService SpacesChatTemporary { get; }
    public ISpacesAgentWorkspaceService SpacesAgentWorkspace { get; }
    public ISpacesAssistantService SpacesAssistant { get; }
    public ISpacesTeamVisibilityService SpacesTeamVisibility { get; }
    public ISpacesStudyService SpacesStudy { get; }
    public ISpacesStudyAssessmentService SpacesStudyAssessment { get; }

    public PrincipalRef Owner { get; private set; } = new("user:jacob", PrincipalKind.User);
    public Scope OwnerScope { get; private set; } = new("local", "main", "user:jacob");
    public Session OwnerSession { get; private set; } = new("", "", "", null, default, null, "", new Scope("", "", ""), "");
    public RequestContext OwnerContext { get; private set; } = RequestContext.For(new PrincipalRef("user:jacob", PrincipalKind.User), new Scope("local", "main", "user:jacob"));
    public string? RecoveryCode { get; private set; }

    private static ActionAuthorisationPolicy OperationRuntimeActionPolicy(string dataDirectory) => new(
        "runtime-operation-policy",
        "Autonomous",
        dataDirectory,
        AllowedCategories:
        [
            "operation.pure", "operation.localread", "operation.localwrite",
            "operation.externalreversible", "operation.externalirreversible",
            "application.automation", "ai.tool", "automation.background",
            "shell.command", "powershell", "python", "generated-script",
            "mcp.tool", "subagent.delegation", "browser", "network",
            "filesystem.read", "filesystem.write", "filesystem.delete",
            "docs.read", "build.test", "scheduled.background"
        ],
        ExcludedPaths: [$"{dataDirectory.TrimEnd('/', '\\')}/.env", $"{dataDirectory.TrimEnd('/', '\\')}/.git"],
        ProtectedApplications: ["Easy Anti-Cheat", "FortniteLauncher", "Windows Security"],
        ProtectedDirectories: [],
        AllowedDomains: [],
        DeniedDomains: [],
        ProhibitedCategories: ["privileged", "security.config", "auth.credential"],
        ProhibitedKeywords: ["disable antivirus", "disable firewall", "bypass anti-cheat", "patch anti-cheat"],
        AllowNetwork: true,
        AllowElevation: false,
        MaxDeletionCount: 20,
        MaxWriteBytes: 10_000_000,
        RequireAuthenticatedApprovalForIrreversible: false,
        SemanticReviewEnabled: true);

    public static async Task<V10Runtime> CreateAsync(string dataDirectory, string ownerPassword, string ownerId = "user:jacob", string tenant = "local", string workspace = "main")
    {
        V10Guard.Required(dataDirectory, nameof(dataDirectory));
        V10Guard.Required(ownerPassword, nameof(ownerPassword));
        var runtime = new V10Runtime(Path.GetFullPath(dataDirectory));
        await runtime.InitializeAsync(ownerId, ownerPassword, tenant, workspace).ConfigureAwait(false);
        return runtime;
    }

    private async Task InitializeAsync(string ownerId, string password, string tenant, string workspace)
    {
        Owner = new PrincipalRef(ownerId, PrincipalKind.User);
        OwnerScope = new Scope(tenant, workspace, ownerId);
        var marker = Path.Combine(_dataDirectory, ".bootstrapped");

        if (!File.Exists(marker))
        {
            var registration = new PrincipalRegistration(ownerId, PrincipalKind.User, "Jacob (local owner profile)", password, "recovery-contact:local-owner");
            try
            {
                var registered = await Identity.RegisterPrincipalAsync(registration, RequestContext.For(Owner, OwnerScope)).ConfigureAwait(false);
                RecoveryCode = registered.RecoveryCode;
            }
            catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.Conflict)
            {
                RecoveryCode = null;
            }

            var auth = await Identity.AuthenticateAsync(new AuthenticationRequest(ownerId, "password", password, WorkspaceId: workspace), RequestContext.For(Owner, OwnerScope)).ConfigureAwait(false);
            if (!auth.Authenticated || auth.Session is null)
            {
                throw V10Guard.Denied("trust.unauthenticated", "F-TRUST", "The seeded owner could not be authenticated.");
            }

            OwnerSession = auth.Session;
            OwnerContext = RequestContext.For(Owner, OwnerScope, auth.Session.SessionId);

            foreach (var capability in SeededCapabilities)
            {
                var descriptor = new CapabilityDescriptor
                {
                    CapabilityId = capability,
                    Version = V10Guard.Required(RuntimeVersion, nameof(RuntimeVersion)),
                    Owner = capability.StartsWith("guardian.", StringComparison.Ordinal) || capability.StartsWith("sandbox.", StringComparison.Ordinal) ? "F-TRUST" : capability.StartsWith("platform.", StringComparison.Ordinal) || capability.StartsWith("device.", StringComparison.Ordinal) ? "F-PLAT" : capability.StartsWith("resource.", StringComparison.Ordinal) || capability.StartsWith("transfer.", StringComparison.Ordinal) ? "F-INFO" : capability.StartsWith("command.", StringComparison.Ordinal) || capability.StartsWith("notification.", StringComparison.Ordinal) ? "F-IFACE" : capability.StartsWith("memory.", StringComparison.Ordinal) || capability.StartsWith("tool", StringComparison.Ordinal) || capability.StartsWith("blitz.", StringComparison.Ordinal) ? "F-INTEL" : "F-DEV",
                    Provider = "v10-runtime",
                    EntryPoints = [capability],
                    Effects = [capability is "transfer.import" or "transfer.export" or "blitz.action" or "deploy.apply" ? EffectClass.ExternalReversible : EffectClass.LocalWrite],
                    RequiredScopes = ["use"],
                    PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
                    BackendMatrix = ["in-process"],
                    Description = $"Seeded V10.1 capability {capability}."
                };
                await Permissions.RegisterCapabilityAsync(descriptor, OwnerContext).ConfigureAwait(false);
            }

            await Permissions.IssueGrantAsync(
                new GrantInput(ownerId, "*", "*", AllScopes),
                OwnerContext).ConfigureAwait(false);

            await SeedAsync().ConfigureAwait(false);
            await File.WriteAllTextAsync(marker, DateTimeOffset.UtcNow.ToString("O"), Encoding.UTF8).ConfigureAwait(false);
        }
        else
        {
            var auth = await Identity.AuthenticateAsync(new AuthenticationRequest(ownerId, "password", password, WorkspaceId: workspace), RequestContext.For(Owner, OwnerScope)).ConfigureAwait(false);
            if (!auth.Authenticated || auth.Session is null)
            {
                throw V10Guard.Denied("trust.unauthenticated", "F-TRUST", "The owner password was not accepted for this data directory.");
            }

            OwnerSession = auth.Session;
            OwnerContext = RequestContext.For(Owner, OwnerScope, auth.Session.SessionId);
        }

        await EnsureReferencePoliciesAsync().ConfigureAwait(false);
    }

    private async Task EnsureReferencePoliciesAsync()
    {
        foreach (var type in new[] { "folder", "document", "file", "note" })
        {
            var existing = await References.ResolveSourceOfTruthAsync(type, OwnerContext).ConfigureAwait(false);
            if (existing is not null && existing.Owner == "files")
            {
                continue;
            }

            await References.RegisterSourceOfTruthAsync(
                new SourceOfTruthPolicy(
                    type,
                    "files",
                    "v10.resource-reference/1.0",
                    ["reference", "copy", "fork", "move", "delete", "restore"],
                    1),
                OwnerContext).ConfigureAwait(false);
        }
    }

    private async Task SeedAsync()
    {
        foreach (var owner in new[] { Owner.PrincipalId, "ownerA", "ownerB" })
        {
            foreach (var type in new[] { "folder", "document", "file", "note" })
            {
                await Resources.RegisterTypeAsync(
                    new ResourceTypeDescriptor(type, "1.0.0", type, owner, [], []),
                    OwnerContext).ConfigureAwait(false);
            }
        }

        await Themes.DefineThemeAsync(
            new ThemeDefinition(
                "professional.dark",
                "Professional",
                "dark",
                new Dictionary<string, string>
                {
                    ["color.bg"] = "#0f1115",
                    ["color.surface"] = "#161a22",
                    ["color.text"] = "#f5f7fa",
                    ["color.accent"] = "#7c5cff",
                    ["color.danger"] = "#ff6b6b",
                    ["typography.family"] = "Montserrat",
                    ["typography.size.body"] = "14px",
                    ["spacing.control"] = "8px",
                    ["radius.control"] = "12px",
                    ["focus.ring"] = "#a99cff",
                    ["motion.duration"] = "160ms"
                },
                ["text-on-bg>=7", "text-on-surface>=7"],
                "9to1 Design",
                "10.1.0"),
            OwnerContext).ConfigureAwait(false);

        await Themes.DefineThemeAsync(
            new ThemeDefinition(
                "professional.light",
                "Professional",
                "light",
                new Dictionary<string, string>
                {
                    ["color.bg"] = "#f7f8fb",
                    ["color.surface"] = "#ffffff",
                    ["color.text"] = "#111827",
                    ["color.accent"] = "#5b3df5",
                    ["color.danger"] = "#b42318",
                    ["typography.family"] = "Montserrat",
                    ["typography.size.body"] = "14px",
                    ["spacing.control"] = "8px",
                    ["radius.control"] = "12px",
                    ["focus.ring"] = "#3b2fb3",
                    ["motion.duration"] = "160ms"
                },
                ["text-on-bg>=7", "text-on-surface>=7"],
                "9to1 Design",
                "10.1.0"),
            OwnerContext).ConfigureAwait(false);

        var aliases = new (string Legacy, string Canonical, string Category, bool Reader, string Notes)[]
        {
            ("CUI", "9UI", "interface-framework", true, "CUI is the historical name; .cui compatibility readers load into the canonical 9UI runtime."),
            ("Plugins", "Actions and External App Connectors", "product-category", true, "Legacy plug-in packages/manifests map to extension packages; exposed operations are Actions and connector definitions are External App Connectors."),
            ("MCP plugins", "External App Connectors (MCP compatibility transport)", "connector", true, "MCP endpoints are bounded compatibility adapters behind MIP; there is no MCP-first product category."),
            ("browser-use", "Blitz through MIP", "computer-use", true, "Browser-use and screenshot-first calls map to one Blitz session with negotiated representations."),
            ("computer-use", "Blitz through MIP", "computer-use", true, "Computer interaction uses Blitz sessions opened through MIP."),
            ("Mini-Computer", "Sub-Computer", "compute", true, "Former Mini-Computer name resolves to the canonical Sub-Computer."),
            ("conversation runtime", "Thread", "intelligence", true, "Conversation identity maps to stable ThreadID; runs are attempts."),
            ("agent run", "Thread Run", "intelligence", true, "Legacy run identifiers map to Run attempts under the stable Thread."),
            ("project.godot", ".9to1game/.scene (legacy Godot adapter)", "games", true, "Legacy Godot projects remain accessible through a versioned adapter; new projects are UE6."),
            ("Immersive Editor", "Games editor (UE6)", "games-editor", true, "Historical immersive-editor names map to the canonical Games editor feature set.")
        };
        foreach (var alias in aliases)
        {
            await Aliases.RegisterAsync(alias.Legacy, alias.Canonical, alias.Category, alias.Reader, alias.Notes, OwnerContext).ConfigureAwait(false);
        }

        await Tools.RegisterToolAsync(
            new CapabilityDescriptor
            {
                CapabilityId = "tools.get_current_time",
                Version = RuntimeVersion,
                Owner = "F-INTEL",
                Provider = "dulche",
                Consumers = ["F-INFERENCE.UI", "F-AGENT"],
                EntryPoints = ["tools.get_current_time"],
                Effects = [EffectClass.Pure],
                RequiredScopes = ["use"],
                PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
                BackendMatrix = ["dulche-runtime"],
                Description = "Returns a fresh read-only trusted current-time snapshot: local ISO date/time with UTC offset, weekday, IANA timezone, UTC instant, Unix timestamp and clock/timezone provenance."
            },
            new CurrentTimeToolHandler(LiveTime),
            OwnerContext).ConfigureAwait(false);
    }

    public RequestContext ContextFor(PrincipalRef principal, Scope scope, string? sessionId = null) => RequestContext.For(principal, scope, sessionId);

    public async Task<RequestContext> RegisterAndAuthenticateAsync(string principalId, PrincipalKind kind, string displayName, string password, string? workspaceId = null)
    {
        var scope = new Scope(OwnerScope.TenantId, workspaceId ?? OwnerScope.WorkspaceId, principalId);
        try
        {
            await Identity.RegisterPrincipalAsync(new PrincipalRegistration(principalId, kind, displayName, password), ContextFor(new PrincipalRef(principalId, kind), scope)).ConfigureAwait(false);
        }
        catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.Conflict)
        {
            // An existing verification principal is authenticated below with its supplied password.
        }

        var auth = await Identity.AuthenticateAsync(new AuthenticationRequest(principalId, "password", password, WorkspaceId: scope.WorkspaceId), ContextFor(new PrincipalRef(principalId, kind), scope)).ConfigureAwait(false);
        if (!auth.Authenticated || auth.Session is null)
        {
            throw V10Guard.Denied("trust.unauthenticated", "F-TRUST", $"Verification principal '{principalId}' could not authenticate.");
        }

        return RequestContext.For(new PrincipalRef(principalId, kind), scope, auth.Session.SessionId);
    }

    private static byte[] LoadOrCreateSigningKey(string rootDirectory)
    {
        var path = Path.Combine(rootDirectory, "signing.key");
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length >= 32)
            {
                return existing[..32];
            }
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(path, key);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return key;
    }
}

/// <summary>Owner-side data exporter used by PrivacyService to write a real scoped export bundle.</summary>
public sealed class RegistryDataExporter : IDataExporter
{
    private readonly string _rootDirectory;
    public IResourceRegistry? Registry { get; set; }

    public RegistryDataExporter(string rootDirectory)
    {
        _rootDirectory = rootDirectory;
        Directory.CreateDirectory(Path.Combine(rootDirectory, "exports"));
    }

    public async Task<OwnerOutcome> ExportAsync(string subjectId, string destinationOwner, RequestContext ctx, CancellationToken ct = default)
    {
        if (Registry is null)
        {
            return new OwnerOutcome("data", "blocked", "no resource registry is attached");
        }

        var resources = await Registry.ListAsync(ctx.Scope, ctx, ct).ConfigureAwait(false);
        var owned = new List<object>();
        foreach (var resource in resources.Where(item => item.Ref.Owner == subjectId))
        {
            var resolved = await Registry.ResolveAsync(resource.Ref, ctx, ct).ConfigureAwait(false);
            if (resolved.Resource is not null)
            {
                owned.Add(new { resource = resolved.Resource.Ref.IdentityKey, revision = resolved.Resource.Ref.Revision, title = resolved.Resource.Title, content = resolved.Resource.Content });
            }
        }

        var path = Path.Combine(_rootDirectory, "exports", $"data-export-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, V10Json.Serialize(new { subjectId, destinationOwner, exportedAt = DateTimeOffset.UtcNow, resources = owned }), ct).ConfigureAwait(false);
        return new OwnerOutcome(subjectId, "exported", $"{owned.Count} resources written to {destinationOwner}");
    }
}

public sealed class CurrentTimeToolHandler : IToolHandler
{
    private readonly ILiveTimeService? _liveTime;

    public CurrentTimeToolHandler(ILiveTimeService? liveTime = null) => _liveTime = liveTime;

    public async Task<string> InvokeAsync(string argsJson, OperationEnvelope operation, RequestContext ctx, CancellationToken ct = default)
    {
        _ = argsJson;
        ct.ThrowIfCancellationRequested();
        if (_liveTime is not null)
        {
            var snapshot = await _liveTime.CaptureForToolAsync(operation, ctx, ct).ConfigureAwait(false);
            return V10Json.Serialize(snapshot);
        }

        return DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    }
}

public sealed class LocalDeploymentTarget : IDeploymentTarget
{
    public string TargetId => "local-target";

    public Task<OwnerOutcome> ApplyAsync(DeploymentPlan plan, RequestContext ctx, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new OwnerOutcome("local-target", "applied", $"deployment {plan.DeploymentId} applied to {plan.Environment}"));
    }

    public Task<OwnerOutcome> RollbackAsync(DeploymentPlan plan, RequestContext ctx, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new OwnerOutcome("local-target", "rolled_back", $"deployment {plan.DeploymentId} rolled back to {plan.RollbackPlan}"));
    }
}
