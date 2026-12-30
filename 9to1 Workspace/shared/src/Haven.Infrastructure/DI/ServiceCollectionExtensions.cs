/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/ServiceCollectionExtensions.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns ServiceCollectionExtensions. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Reflection;
using Haven.Application;
using Haven.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Haven.Infrastructure;

/// <summary>
/// Represents service collection extensions and keeps its related state and behavior together.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Performs the add haven infrastructure step owned by this component.
    /// </summary>
    public static IServiceCollection AddHavenInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IAppPaths, AppPaths>();
        services.AddSingleton<AssistantTeamStore>();
        services.AddSingleton<IAssistantTeamStore>(provider => provider.GetRequiredService<AssistantTeamStore>());
        services.AddSingleton<IBoardsWorkspaceService, BoardsWorkspaceService>();
        services.AddSingleton<PrivacyPreferenceStore>();
        services.AddSingleton<IPrivacyPreferenceStore>(provider => provider.GetRequiredService<PrivacyPreferenceStore>());
        services.AddSingleton<ProductionDiagnostics>();
        services.AddSingleton<IProductionDiagnostics>(provider => provider.GetRequiredService<ProductionDiagnostics>());
        services.AddSingleton<INotesDocumentValidator, NotesDocumentValidator>();
        services.AddSingleton<INotesDocumentMigrator, NotesDocumentMigrator>();
        services.AddSingleton<NotesRepository>();
        services.AddSingleton<VerifiedNotesRepository>();
        services.AddSingleton<MigratingNotesRepository>();
        services.AddSingleton<INotesRepository>(provider => provider.GetRequiredService<MigratingNotesRepository>());
        services.AddSingleton<IWriteNativeDocumentPackageStore, WriteNativeDocumentPackageStore>();
        services.AddSingleton<IWriteDraftJournal>(provider => FileWriteDraftJournal.UnderDataDirectory(provider.GetRequiredService<IAppPaths>().DataDirectory));
        services.AddSingleton<IWriteSpellChecker>(provider => new HunspellSpellChecker(Path.Combine(provider.GetRequiredService<IAppPaths>().DataDirectory, "Write", "user-dictionary.txt")));
        services.AddSingleton<NotesImportExportService>();
        services.AddSingleton<MigratingNotesImportExportService>();
        services.AddSingleton<INotesImportExportService>(provider => provider.GetRequiredService<MigratingNotesImportExportService>());
        services.AddSingleton<IPresentRepository, PresentRepository>();
        services.AddSingleton<IPresentExportService, PresentPptxExportService>();
        services.AddSingleton<IPresentImportService, PresentPptxImportService>();
        services.AddSingleton<IDocumentShapeGallery, DocumentShapeGalleryRepository>();
        services.AddSingleton<DataWorkbookRepository>();
        services.AddSingleton<IDataWorkbookRepository>(provider => provider.GetRequiredService<DataWorkbookRepository>());
        services.AddSingleton<IDataGuardedWorkbookRepository>(provider => provider.GetRequiredService<DataWorkbookRepository>());
        services.AddTransient<DataLocalRecordSessionFactory>();
        services.AddSingleton<IDataWorkbookFormatService, DataXlsxFormatService>();
        services.AddSingleton<IDataWorkbookQueryService, DataWorkbookQueryService>();
        services.AddSingleton<NotesAttachmentStore>();
        services.AddSingleton<SecureNotesAttachmentStore>();
        services.AddSingleton<INotesAttachmentStore>(provider => provider.GetRequiredService<SecureNotesAttachmentStore>());
        services.AddSingleton<INotesMediaAssetService, NotesMediaAssetService>();
        services.AddSingleton<IImagineProjectRepository, ImagineProjectRepository>();
        services.AddSingleton<IImagineSemanticService, ImagineSemanticService>();
        services.AddSingleton<IImagineAssistantService, ImagineAssistantService>();
        services.AddSingleton<DatabaseMaintenanceService>();
        services.AddSingleton<IDatabaseMaintenance>(provider => provider.GetRequiredService<DatabaseMaintenanceService>());
        services.AddSingleton<DatabaseRestoreService>();
        services.AddSingleton<SecureDatabaseRestoreService>();
        services.AddSingleton<IDatabaseRestoreService>(provider => provider.GetRequiredService<SecureDatabaseRestoreService>());
        services.AddSingleton<StartupRecoveryCoordinator>();
        services.AddSingleton<CleanResetStartupRecoveryCoordinator>();
        services.AddSingleton<IStartupRecoveryCoordinator>(provider => provider.GetRequiredService<CleanResetStartupRecoveryCoordinator>());
        services.AddSingleton<RuntimeRecoveryLedger>();
        services.AddSingleton<IRuntimeRecoveryLedger>(provider => provider.GetRequiredService<RuntimeRecoveryLedger>());
        services.AddSingleton<IRecoverySafetyProbe, RecoverySafetyProbe>();
        services.AddSingleton<IDiagnosticsBundleService, DiagnosticsBundleService>();
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<IAppDatabase, ConversationProductionDatabase>();
        services.AddSingleton<ISqliteConnectionFactory>(provider => provider.GetRequiredService<SqliteDatabase>());
        services.AddSingleton<IExecutionEventRepository, ExecutionEventRepository>();
        services.AddSingleton<IActionFeedbackRepository, ActionFeedbackRepository>();
        services.AddSingleton<IRemediationRepository, RemediationRepository>();
        services.AddSingleton<IExternalAgentTaskRepository, ExternalAgentTaskRepository>();
        services.AddSingleton<IHavenNotificationRepository, HavenNotificationRepository>();
        services.AddSingleton<IWorkspaceSessionRepository, WorkspaceSessionRepository>();
        services.AddSingleton<IExtensionRepository, ExtensionRepository>();
        services.AddSingleton<ExecutionEventHub>();
        services.AddSingleton<IExecutionEventSink>(provider => provider.GetRequiredService<ExecutionEventHub>());
        services.AddSingleton<ITaskExecutionRepository, TaskExecutionRepository>();
        services.AddSingleton<ExecutionTraceService>();
        services.AddSingleton<AutonomousRecoveryService>();
        services.AddSingleton<RemediationContinuationRegistry>();
        services.AddSingleton<ExternalAgentTaskService>();
        services.AddSingleton<HavenNotificationService>();
        services.AddSingleton<ConversationSafetyService>();
        services.AddSingleton<IConversationSafetyService>(provider => provider.GetRequiredService<ConversationSafetyService>());
        services.AddSingleton<ITextEmbeddingService, LocalHashEmbeddingService>();
        services.AddSingleton<RetrievalIndexService>();
        services.AddSingleton<IRetrievalIndexService>(provider => provider.GetRequiredService<RetrievalIndexService>());
        services.AddSingleton<IRetrievalSearchService>(provider => provider.GetRequiredService<RetrievalIndexService>());
        services.AddSingleton<ProviderUsageCaptureBuffer>();
        services.AddSingleton<IProviderPricingService, ProviderPricingService>();
        services.AddSingleton<IModelUsageRepository, ModelUsageRepository>();
        services.AddSingleton<IConversationApprovalPolicyStore, SqliteConversationApprovalPolicyStore>();
        services.AddSingleton<ConversationApprovalPolicyService>();
        services.AddSingleton<ConversationRepository>();
        // Mesh's registered model provider borrows the conversation store. Resolve
        // the catalogue only when accounting for an actual assistant message.
        services.AddSingleton(provider => new Lazy<IModelProviderRegistry>(provider.GetRequiredService<IModelProviderRegistry>));
        services.AddSingleton<UsageTrackingConversationRepository>();
        services.AddSingleton<IConversationRepository>(provider => provider.GetRequiredService<UsageTrackingConversationRepository>());
        services.AddSingleton<ConversationProductionRepository>();
        services.AddSingleton<SafeConversationProductionRepository>();
        services.AddSingleton<IConversationProductionRepository>(provider => provider.GetRequiredService<SafeConversationProductionRepository>());
        services.AddSingleton<IConversationVersioningService, ConversationVersioningService>();
        services.AddSingleton<IConversationExportService, ConversationExportService>();
        services.AddSingleton<ILocalConversationShareService, LocalConversationShareService>();
        services.AddSingleton<ILocalMediaToolLocator, LocalMediaToolLocator>();
        services.AddSingleton<MessageAttachmentService>();
        services.AddSingleton<SafeMessageAttachmentService>();
        services.AddSingleton<IMessageAttachmentService>(provider => provider.GetRequiredService<SafeMessageAttachmentService>());
        services.AddSingleton<IContainerRepository, ContainerRepository>();
        services.AddSingleton<IContainerResourceRepository, ContainerResourceRepository>();
        services.AddSingleton<ICatalogRepository, CatalogRepository>();
        services.AddSingleton<IAgentRunRepository, AgentRunRepository>();
        services.AddSingleton<ICapabilityRepository, CapabilityRepository>();
        services.AddSingleton<IExternalConnectionRepository, ExternalConnectionRepository>();
        services.AddSingleton<McpConnectionClient>();
        services.AddSingleton<IMcpConnectionClient>(provider => provider.GetRequiredService<McpConnectionClient>());
        services.AddSingleton<ExternalConnectionRegistryService>();
        services.AddSingleton<IConnectorReadClient, ConnectorReadClient>();
        services.AddSingleton<IMcpInvocationAuthorizer, HomeMcpInvocationAuthorizer>();
        services.AddSingleton<McpToolRuntime>(provider => new(
            provider.GetRequiredService<IExternalConnectionRepository>(),
            provider.GetRequiredService<IMcpConnectionClient>(),
            provider.GetRequiredService<IMcpInvocationAuthorizer>()));
        services.AddSingleton<CapabilityRegistryService>();
        services.AddSingleton<IGenUiTemplateRepository, GenUiTemplateRepository>();
        services.AddSingleton<IGenUiAppRepository, GenUiAppRepository>();
        services.AddSingleton<GenUiAppSessionService>();
        services.AddSingleton<GenUiInstanceStore>();
        services.AddSingleton<GenUiLiveActivityTracker>();
        services.AddSingleton<GenUiLocalActionRegistry>();
        services.AddSingleton<IGenUiEventHandler>(provider => provider.GetRequiredService<GenUiLocalActionRegistry>());
        services.AddSingleton<GenUiAppEventHandler>();
        services.AddSingleton<IGenUiEventHandler>(provider => provider.GetRequiredService<GenUiAppEventHandler>());
        services.AddSingleton<CalculatorTemplateRuntime>();
        services.AddSingleton<StructuredFormTemplateRuntime>();
        services.AddSingleton<ChoicePromptTemplateRuntime>();
        services.AddSingleton<ChecklistTemplateRuntime>();
        services.AddSingleton<DataGridTemplateRuntime>();
        services.AddSingleton<CardDeckTemplateRuntime>();
        services.AddSingleton<GraphTemplateRuntime>();
        services.AddSingleton<TaskListTemplateRuntime>();
        services.AddSingleton<DashboardTemplateRuntime>();
        services.AddSingleton<AssessmentTemplateRuntime>();
        services.AddSingleton<WorkflowTemplateRuntime>();
        services.AddSingleton<CustomTemplateRuntime>();
        services.AddSingleton<BoundedGenUiEventAuditSink>();
        services.AddSingleton<IGenUiEventAuditSink>(provider => provider.GetRequiredService<BoundedGenUiEventAuditSink>());
        services.AddSingleton<GenerativeUiEventRouter>();
        services.AddSingleton<IWorkspaceStateRepository, WorkspaceStateRepository>();
        services.AddSingleton<IProjectIntelligenceService, ProjectIntelligenceService>();
        services.AddSingleton<IAutomationRepository, AutomationRepository>();
        services.AddSingleton<ITrainingRepository, TrainingRepository>();
        services.AddSingleton<IDashboardRepository, DashboardRepository>();
        services.AddSingleton<IDashboardLayoutRepository, DashboardLayoutRepository>();
        services.AddSingleton<IDashboardTileProviderRegistry, DashboardTileProviderRegistry>();
        services.AddSingleton<ICallRepository, CallRepository>();
        services.AddSingleton<ISpeechInputService, WindowsSpeechInputService>();
        services.AddSingleton<ISpeechOutputService, SystemSpeechOutputService>();
        services.AddSingleton<IScreenShareService, UnsupportedScreenShareService>();
        services.AddHttpClient<ISpeechModelManager, WhisperModelManager>(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<CallOptimizedOllamaClient>();
        services.AddSingleton<CallCoordinator>();
        services.AddSingleton<ResponsiveCallCoordinator>();
        services.AddSingleton<VoiceProfileCatalog>();
        services.AddSingleton<KnowledgeLibraryService>();
        services.AddSingleton<IKnowledgeLibrary>(provider => provider.GetRequiredService<KnowledgeLibraryService>());
        services.AddSingleton<IMemoryQuerySource>(provider => provider.GetRequiredService<KnowledgeLibraryService>());
        services.AddSingleton<IApiBank, ApiBankService>();
        services.AddSingleton<IKnowledgeMaintenanceService, KnowledgeMaintenanceService>();
        services.AddSingleton<BackgroundLearningScheduler>();
        services.AddSingleton<IBackgroundLearningScheduler>(provider => provider.GetRequiredService<BackgroundLearningScheduler>());
        services.AddSingleton<PermissionDecisionEngine>();
        services.AddSingleton<IPermissionDecisionEngine>(provider => provider.GetRequiredService<PermissionDecisionEngine>());
        services.AddSingleton<IPermissionOriginalEffectFence>(provider => provider.GetRequiredService<PermissionDecisionEngine>());
        services.AddSingleton<ICallCoordinator>(provider => provider.GetRequiredService<ResponsiveCallCoordinator>());
        services.AddSingleton<ILegacyStateMigrator, LegacyStateMigrator>();
        services.AddSingleton<IWorkspaceToolService, WorkspaceToolService>();
        services.AddSingleton<ITerminalSessionFactory, PowerShellTerminalSessionFactory>();
        services.AddSingleton<IWorkspaceTransactionService, WorkspaceTransactionService>();
        services.AddSingleton<ILanguageServerConfigurationStore, LanguageServerConfigurationStore>();
        services.AddSingleton<ILanguageServerClientFactory, LanguageServerClientFactory>();
        services.AddSingleton<ProductionCodeIntelligenceService>();
        services.AddSingleton<ICodeIntelligenceService, SafeModeCodeIntelligenceService>();
        services.AddSingleton<IAdvancedCodeIntelligenceService, AdvancedCodeIntelligenceService>();
        services.AddSingleton<IComputerUseSessionController, ComputerUseSessionController>();
        services.AddSingleton<IComputerToolService, WindowsComputerToolService>();
        services.AddSingleton<Haven.Application.Automations.IDeviceActionProvider, Haven.Application.Automations.WindowsComputerDeviceActionProvider>();
        services.AddSingleton<Haven.Application.Automations.DeviceActionRouter>();
        services.AddSingleton<Haven.Application.Automations.DeviceAutomationNodeExecutor>();
        services.AddSingleton<Haven.Application.Automations.BuiltInAutomationActionNodeExecutor>();
        services.AddSingleton<Haven.Application.Automations.IAutomationGraphAiEditor, Haven.Application.Automations.AutomationGraphAiEditor>();
        services.AddSingleton<DulcheCapabilityResolver>();
        services.AddHttpClient<OllamaClient>(client =>
        {
            var endpoint = Environment.GetEnvironmentVariable("OLLAMA_HOST")?.Trim();
            if (string.IsNullOrWhiteSpace(endpoint)) endpoint = "http://127.0.0.1:11434/";
            if (!endpoint.EndsWith("/", StringComparison.Ordinal)) endpoint += "/";
            client.BaseAddress = new Uri(endpoint, UriKind.Absolute);
            client.Timeout = ProviderStreamDeadline.Response;
            ProviderStreamDeadline.LimitModelBuffer(client);
        });
        services.AddSingleton<IOllamaClient>(provider => provider.GetRequiredService<OllamaClient>());
        services.AddSingleton<ILocalOllamaClient, LocalOllamaClientAdapter>();

        services.AddHttpClient("Haven.ModelProvider.openai")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        // Secondary image GETs have no provider/ambient credentials or redirect capability.
        // Returned same-origin signed URLs may carry query material; do not log this named client.
        services.AddHttpClient(OpenAiImagineGenerationService.ImageDownloadClientName)
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
                Credentials = null, DefaultProxyCredentials = null, PreAuthenticate = false
            });
        services.AddHttpClient("Haven.ModelProvider.openrouter")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddHttpClient("Haven.ModelProvider.openai-compatible")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddHttpClient("Haven.ModelProvider.anthropic");
        services.AddHttpClient("Haven.ModelProvider.gemini");
        services.AddSingleton<IProviderConfigurationStore, ProviderConfigurationStore>();
        services.AddSingleton<IProviderSecretStore, WindowsProviderSecretStore>();
        services.AddSingleton<IHuggingFaceModelService>(provider => HuggingFaceModelService.Create(
            provider.GetRequiredService<IProviderSecretStore>(), provider.GetRequiredService<IAppPaths>()));
        services.AddSingleton<IModelFallbackOrderStore, VersionedModelFallbackOrderStore>();
        services.AddSingleton<IFallbackGroupStore, VersionedModelFallbackGroupStore>();
        services.AddSingleton<IModelPersonalisationStore, VersionedModelPersonalisationStore>();
        services.AddSingleton<IModelPermissionStore, VersionedModelPermissionStore>();
        services.AddSingleton<ModelPersonalityService>();
        services.AddSingleton<ModelPermissionEvaluator>();
        services.AddSingleton<IDefaultProviderStore, VersionedDefaultProviderStore>();
        services.AddSingleton<CheckpointService>();
        services.AddSingleton<ICheckpointExecutionObservationSource>(provider => provider.GetRequiredService<CheckpointService>());
        services.AddSingleton<ICheckpointRepository, SqliteCheckpointRepository>();
        services.AddSingleton<ICheckpointRestorer, WorkspaceCheckpointRestorer>();
        services.AddSingleton<IProjectInstructionSource, ProjectInstructionFileSource>();
        services.AddSingleton<IImagineGenerationService, OpenAiImagineGenerationService>();
        services.AddSingleton<ImagineGenerationCommand>();
        services.AddSingleton<RemediationCoordinator>();
        // Task identity is scoped to the local execution host, separate from Home/resource grants.
        services.AddSingleton<HostLocalTaskActorSource>();
        services.AddSingleton<WorkspaceTaskRunReceiptAuthority>();
        services.AddSingleton<ITaskRunActionReceiptAuthority>(provider => provider.GetRequiredService<WorkspaceTaskRunReceiptAuthority>());
        services.AddSingleton<TaskRunCentralCloudUsePermissionSource>(provider => new TaskRunCentralCloudUsePermissionSource(
            provider.GetRequiredService<HostLocalTaskActorSource>(),
            provider.GetRequiredService<PermissionDecisionEngine>()));
        services.AddSingleton<ITaskRunCloudUsePermissionSource>(provider => provider.GetRequiredService<TaskRunCentralCloudUsePermissionSource>());
        services.AddSingleton<TaskRunConfiguredCloudAdmissionSource>(provider => new TaskRunConfiguredCloudAdmissionSource(
            provider.GetRequiredService<HostLocalTaskActorSource>(),
            provider.GetRequiredService<IProviderConfigurationStore>(),
            provider.GetRequiredService<IProviderSecretStore>(),
            provider.GetRequiredService<IPrivacyPreferenceStore>(),
            provider.GetRequiredService<IConversationRepository>(),
            (task, run, attempt, token) => provider.GetRequiredService<TaskExecutionCoordinator>()
                .TryGetIssuedAttemptAsync(task, run, attempt, token),
            knowledge: provider.GetService<IKnowledgeLibrary>(),
            cloudUsePermission: provider.GetRequiredService<ITaskRunCloudUsePermissionSource>()));
        services.AddSingleton<ITaskRunCloudAdmissionSource>(provider => provider.GetRequiredService<TaskRunConfiguredCloudAdmissionSource>());
        services.AddSingleton<ITaskRunProviderContextCapture>(provider => provider.GetRequiredService<TaskRunConfiguredCloudAdmissionSource>());
        services.AddSingleton<ITaskRunProviderContextAuthority>(provider => provider.GetRequiredService<TaskRunConfiguredCloudAdmissionSource>());
        services.AddSingleton<TaskRunPermissionAuthority>(provider =>
        {
            var originalAuthority = new TaskRunPermissionAuthority(
            provider.GetRequiredService<HostLocalTaskActorSource>(),
            provider.GetRequiredService<IModelProviderRegistry>(),
            provider.GetRequiredService<IProviderConfigurationStore>(),
            provider.GetRequiredService<IPrivacyPreferenceStore>(),
            provider.GetRequiredService<ModelPermissionEvaluator>(),
            cloud: provider.GetRequiredService<ITaskRunCloudAdmissionSource>(),
            receipts: provider.GetRequiredService<ITaskRunActionReceiptAuthority>(),
            routes: provider.GetService<ITaskRunRouteObservationSource>());
            provider.GetService<NativePersonalTaskColdRecoveryHost>()?.ConfigureOriginalAuthority(provider, originalAuthority);
            return originalAuthority;
        });
        services.AddSingleton<ITaskRunAdmissionAuthority>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<ITaskRunCommandAuthority>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<ITaskRunSelectedRouteCapture>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<ITaskRunOriginalSelectedRouteCaptureSource>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<ITaskRunOriginalIssuedRouteConfigurationSource>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<ITaskRunOriginalInferenceAdmissionSource>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<ITaskRunOriginalResponseAdmissionSource>(provider => provider.GetRequiredService<TaskRunPermissionAuthority>());
        services.AddSingleton<TaskRunCloudPermissionRemediationOwner>(provider => new TaskRunCloudPermissionRemediationOwner(
            provider.GetRequiredService<TaskRunCentralCloudUsePermissionSource>(),
            provider.GetRequiredService<TaskRunPermissionAuthority>(),
            () => provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetRequiredService<RemediationCoordinator>(),
            provider.GetRequiredService<IRemediationRepository>(),
            provider.GetRequiredService<RemediationContinuationRegistry>(),
            provider.GetRequiredService<IExecutionEventSink>()));
        services.AddSingleton<TaskRunOriginalFrameOwner>(provider => new TaskRunOriginalFrameOwner(
            (task, run, attempt, token) => provider.GetRequiredService<TaskExecutionCoordinator>()
                .TryGetIssuedAttemptAsync(task, run, attempt, token)));
        services.AddSingleton<ITaskRunOriginalFrameOwner>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        services.AddSingleton<ITaskRunOriginalFrameProcessJoinGuard>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        services.AddSingleton<ITaskRunOriginalAttemptRegistrationSource>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        services.AddSingleton<ITaskRunRuntimeSettlement>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        services.AddSingleton<ITaskRunProviderFailureSettlement>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        services.AddSingleton<ITaskRunOriginalAttemptRetirement>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        services.AddSingleton<ITaskRunOriginalFailedAttemptSettlementSource>(provider => provider.GetRequiredService<TaskRunOriginalFrameOwner>());
        // Lazy descriptors only. A genuine installed-package source is independently required;
        // the global observer is unbound and no Taskless model initialization is authorized.
        services.TryAddSingleton<StrataNativeArtifactSource>(provider => new StrataNativeArtifactSource(
            provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetRequiredService<TaskRunPermissionAuthority>(),
            provider.GetService<IStrataVerifiedInstallationSource>()));
        services.TryAddSingleton<Dulche.Runtime.IOriginalStrataModelSource>(provider => provider.GetRequiredService<StrataNativeArtifactSource>());
        services.TryAddSingleton<Dulche.Runtime.IOriginalStrataWorkerSource>(provider => provider.GetRequiredService<StrataNativeArtifactSource>());
        // Basalt producers mirror the Strata custody pattern. Lazy descriptors only: without a
        // genuine IBasaltVerifiedInstallationSource composed by the host, every acquisition
        // fails closed (BASALT_VERIFIED_INSTALLATION_SOURCE_REQUIRED) and the managed
        // composition below still receives no Basalt sources/profile, so Basalt stays inactive.
        services.TryAddSingleton<BasaltNativeArtifactSource>(provider => new BasaltNativeArtifactSource(
            provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetRequiredService<TaskRunPermissionAuthority>(),
            provider.GetService<IBasaltVerifiedInstallationSource>()));
        services.TryAddSingleton<Dulche.Runtime.IOriginalBasaltModelSource>(provider => provider.GetRequiredService<BasaltNativeArtifactSource>());
        services.TryAddSingleton<Dulche.Runtime.IOriginalBasaltWorkerSource>(provider => provider.GetRequiredService<BasaltNativeArtifactSource>());
        services.TryAddSingleton<StrataRuntimeObservationSource>(provider => new StrataRuntimeObservationSource(
            provider.GetRequiredService<StrataNativeArtifactSource>()));
        services.TryAddSingleton<LlamaCppRuntimeObservationSource>(provider => new LlamaCppRuntimeObservationSource(
            provider.GetRequiredService<LlamaCppModelProvider>(), provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetService<StrataRuntimeObservationSource>()));
        services.TryAddSingleton<Dulche.Runtime.IInferenceRuntimeObservationSource>(provider => provider.GetRequiredService<LlamaCppRuntimeObservationSource>());
        services.TryAddSingleton<IManagedOriginalRequestRuntimeObservationSource>(provider => provider.GetRequiredService<LlamaCppRuntimeObservationSource>());
        services.TryAddSingleton<IStrataOriginalRequestObservationSource>(provider => provider.GetRequiredService<StrataRuntimeObservationSource>());
        services.TryAddSingleton<ManagedDulcheInferenceComposition>(provider =>
        {
            // Basalt registers only when the host composed the genuine verified-installation
            // source + enabled candidate profile (AddHavenApprovedDeveloperBasaltArtifacts).
            // Without them all three stay null and Basalt remains inactive, fail-closed.
            if (provider.GetService<IBasaltVerifiedInstallationSource>() is null)
                return new ManagedDulcheInferenceComposition(
                    provider.GetRequiredService<Dulche.Runtime.IInferenceRuntimeObservationSource>(),
                    provider.GetRequiredService<Dulche.Runtime.IOriginalStrataModelSource>(),
                    provider.GetRequiredService<Dulche.Runtime.IOriginalStrataWorkerSource>());
            var profile = provider.GetService<Dulche.Runtime.BasaltCandidateProfile>()
                ?? throw new InvalidOperationException("A Basalt verified installation source is composed without its candidate profile; register via AddHavenApprovedDeveloperBasaltArtifacts.");
            return new ManagedDulcheInferenceComposition(
                provider.GetRequiredService<Dulche.Runtime.IInferenceRuntimeObservationSource>(),
                provider.GetRequiredService<Dulche.Runtime.IOriginalStrataModelSource>(),
                provider.GetRequiredService<Dulche.Runtime.IOriginalStrataWorkerSource>(),
                provider.GetRequiredService<Dulche.Runtime.IOriginalBasaltModelSource>(),
                provider.GetRequiredService<Dulche.Runtime.IOriginalBasaltWorkerSource>(),
                profile);
        });
        services.TryAddSingleton<IManagedDulcheInferenceCompositionSource>(provider => provider.GetRequiredService<ManagedDulcheInferenceComposition>());
        services.TryAddSingleton<Dulche.Runtime.ConfiguredInferenceEnginePreferences>();
        services.TryAddSingleton<Dulche.Runtime.IInferenceEnginePreferenceSource>(provider => provider.GetRequiredService<Dulche.Runtime.ConfiguredInferenceEnginePreferences>());
        services.AddSingleton<ManagedDulcheRuntimeService>(provider => new ManagedDulcheRuntimeService(
            provider.GetRequiredService<IModelProviderRegistry>(),
            provider.GetRequiredService<IProviderConfigurationStore>(),
            provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetRequiredService<ITaskRunOriginalFrameOwner>(),
            tools: provider.GetService<Dulche.Runtime.IOriginalDulcheProviderToolSource>(),
            contextSource: provider.GetService<Dulche.Runtime.IOriginalDulcheProviderContextSource>(),
            contextAuthority: provider.GetRequiredService<ITaskRunProviderContextAuthority>(),
            toolCoordinator: provider.GetService<Dulche.Runtime.IDulcheToolCoordinator>(),
            inferenceComposition: provider.GetService<IManagedDulcheInferenceCompositionSource>(),
            inferencePreferences: provider.GetService<Dulche.Runtime.IInferenceEnginePreferenceSource>()));
        services.AddSingleton<IManagedDulcheOriginalModelRequestConsumer>(provider => provider.GetRequiredService<ManagedDulcheRuntimeService>());
        services.AddSingleton<IManagedDulcheOriginalInferenceSettingsSource>(provider => provider.GetRequiredService<ManagedDulcheRuntimeService>());
        services.AddSingleton<WorkspaceTaskRunEffectAuthority>();
        services.AddSingleton<IWorkspaceToolFinalFenceAuthority>(provider => provider.GetRequiredService<WorkspaceTaskRunEffectAuthority>());
        services.AddSingleton<WorkspaceTaskRunToolActionOwner>(provider => new WorkspaceTaskRunToolActionOwner(
            () => provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetRequiredService<ITaskRunOriginalFrameOwner>(),
            provider.GetRequiredService<IWorkspaceToolService>(),
            provider.GetRequiredService<CapabilityRegistryService>(),
            provider.GetRequiredService<WorkspaceTaskRunEffectAuthority>(),
            OperatingSystem.IsWindows() ? CapabilityPlatform.Windows :
                OperatingSystem.IsAndroid() ? CapabilityPlatform.Android :
                OperatingSystem.IsLinux() ? CapabilityPlatform.Linux : CapabilityPlatform.None,
            provider.GetRequiredService<WorkspaceTaskRunReceiptAuthority>()));
        services.AddSingleton<ITaskRunToolActionOwner>(provider => provider.GetRequiredService<WorkspaceTaskRunToolActionOwner>());
        services.AddSingleton<TaskExecutionCoordinator>(provider =>
        {
            var originalCoordinator = new TaskExecutionCoordinator(
            provider.GetRequiredService<ITaskExecutionRepository>(),
            provider.GetRequiredService<IExecutionEventSink>(),
            provider.GetService<TimeProvider>(),
            provider.GetRequiredService<ITaskRunAdmissionAuthority>(),
            provider.GetRequiredService<ITaskRunRuntimeSettlement>(),
            provider.GetRequiredService<ICheckpointRepository>(),
            provider.GetRequiredService<ITaskRunToolActionOwner>(),
            provider.GetRequiredService<ICheckpointExecutionObservationSource>(),
            unstartedPermissionSource: provider.GetRequiredService<TaskRunCloudPermissionRemediationOwner>());
            provider.GetService<NativePersonalTaskColdRecoveryHost>()?.ConfigureOriginalCoordinator(provider, originalCoordinator);
            return originalCoordinator;
        });
        services.AddSingleton<ITaskRunOriginalActionAdmissionSource>(provider => provider.GetRequiredService<TaskExecutionCoordinator>());
        services.AddSingleton<ITaskRunOriginalInferenceAttemptSource>(provider => provider.GetRequiredService<TaskExecutionCoordinator>());
        services.AddSingleton<ITaskRunProcessRetirementParticipant>(provider => provider.GetRequiredService<TaskExecutionCoordinator>());
        services.AddSingleton<TaskRunCanonicalProcessRetirementOwner>(provider => new TaskRunCanonicalProcessRetirementOwner(
            provider.GetRequiredService<TaskExecutionCoordinator>(),
            provider.GetRequiredService<AgentTaskRuntimeService>(),
            provider.GetRequiredService<TaskRunPermissionAuthority>(),
            provider.GetRequiredService<TaskRunOriginalFrameOwner>()));
        services.AddSingleton<IProjectPreviewProvider, WebProjectPreviewProvider>();
        services.AddSingleton<IModelProvider>(provider => new OllamaModelProvider(
            provider.GetRequiredService<ILocalOllamaClient>(),
            provider.GetRequiredService<IProviderConfigurationStore>()));
        services.AddSingleton<IModelProvider, OpenAiModelProvider>();
        services.AddSingleton<IModelProvider, OpenRouterModelProvider>();
        services.AddSingleton<IModelProvider, OpenCodeGoModelProvider>();
        services.AddHttpClient("Haven.ModelProvider." + OpenCodeGoModelProvider.ProviderId)
            .AddHttpMessageHandler(() => new OpenCodeGoSessionHeaderHandler());
        services.AddSingleton<IModelProvider, CustomOpenAiCompatibleModelProvider>();
        services.AddHttpClient("Haven.ModelProvider." + StrataLoopbackModelProvider.ProviderId)
            .ConfigurePrimaryHttpMessageHandler(StrataLoopbackModelProvider.CreateTransportHandler)
            .AddHttpMessageHandler(() => new StrataRequestLengthHandler());
        services.AddSingleton<IModelProvider, StrataLoopbackModelProvider>();
        services.AddSingleton<IModelProvider, AnthropicModelProvider>();
        services.AddSingleton<IModelProvider, GeminiModelProvider>();
        services.AddHavenPreviewLocalLlamaCpp();
        services.AddSingleton<IModelProviderRegistry, ModelProviderRegistry>();
        services.AddSingleton<IModelRouter, ModelRouter>();
        services.AddSingleton<ProviderRoutingModelClient>(provider => new ProviderRoutingModelClient(
            provider.GetRequiredService<ILocalOllamaClient>(),
            provider.GetRequiredService<IModelProviderRegistry>(),
            provider.GetRequiredService<IPrivacyPreferenceStore>()));
        services.AddSingleton<ResilientProviderRoutingModelClient>(provider => new ResilientProviderRoutingModelClient(
            provider.GetRequiredService<ProviderRoutingModelClient>(),
            provider.GetRequiredService<IModelProviderRegistry>(),
            provider.GetRequiredService<IProviderConfigurationStore>(),
            provider.GetRequiredService<IPrivacyPreferenceStore>(),
            fallbackOrder: provider.GetService<IModelFallbackOrderStore>(),
            executionEvents: provider.GetService<IExecutionEventSink>(),
            taskCoordinator: provider.GetService<TaskExecutionCoordinator>(),
            routeCapture: provider.GetService<ITaskRunSelectedRouteCapture>(),
            originalFrames: provider.GetService<ITaskRunOriginalFrameOwner>(),
            modelPermissions: provider.GetService<ModelPermissionEvaluator>(),
            taskContextAuthority: provider.GetService<ITaskRunProviderContextAuthority>(),
            catalogueEligibility: provider.GetService<IProviderCatalogueEligibility>(),
            originalModelRequests: provider.GetService<IManagedDulcheOriginalModelRequestConsumer>(),
            coldRecoveryJournal: provider.GetService<ITaskRunColdRecoveryJournal>()));
        services.AddSingleton<IProviderModelClient>(provider => provider.GetRequiredService<ResilientProviderRoutingModelClient>());
        services.AddSingleton<ITaskRunOriginalRequestFailureSource>(provider => provider.GetRequiredService<ResilientProviderRoutingModelClient>());
        services.AddSingleton<ITaskRunOriginalToolCheckpointSelectionSource>(provider => provider.GetRequiredService<ResilientProviderRoutingModelClient>());
        services.AddSingleton<ITaskRunColdToolCheckpointSelectionSource>(provider => provider.GetRequiredService<ResilientProviderRoutingModelClient>());
        services.AddSingleton<ITaskRunOriginalToolResponseDispatchWitnessSource>(provider => provider.GetRequiredService<ResilientProviderRoutingModelClient>());
        services.AddSingleton<INotesAiService>(provider => new NotesAiService(
            provider.GetRequiredService<IProviderModelClient>(),
            provider.GetRequiredService<IProductionDiagnostics>()));

        services.AddSingleton<IModeRegistry, ModeRegistry>();
        services.AddSingleton<IModeUsageRepository, ModeUsageRepository>();
        services.AddSingleton<IPinRepository, PinRepository>();
        services.AddSingleton<ISurfaceRouter, SurfaceRouter>();
        services.AddSingleton<IModeIntentRouter, IntentRouter>();
        services.AddSingleton<IActivityLogRepository, ActivityLogRepository>();
        services.AddSingleton<IConversationMoveRepository, ConversationMoveRepository>();
        services.AddSingleton<ICompanionDockService, CompanionDockService>();
        services.AddSingleton<IBrowserTabHostManager, BrowserTabHostManager>();
        services.AddSingleton<IPlatformShellService, PlatformShellService>();
        services.AddSingleton<IAppDiagnostics, AppDiagnostics>();
        services.AddSingleton<IAppCommandRegistry, AppCommandRegistry>();
        services.AddSingleton<SurfaceOrchestrationService>();
        services.AddSingleton<ModeSeedService>();
        services.AddSingleton<ModeManifestValidator>();
        services.AddSingleton<ModeCreationService>();
        services.AddSingleton<FilesystemActionService>();
        services.AddSingleton<Haven.Application.Automations.BuiltInAutomationActionNodeExecutor>();
        services.AddSingleton<SettingsEncryptionService>();
        services.AddSingleton<SettingsExportService>();
        services.AddSingleton<KeybindingService>();
        services.AddSingleton<AccessibilityService>();
        services.AddSingleton<DiagnosticsService>();
        services.AddSingleton<IConversationPlacementService, ConversationPlacementService>();
        services.AddSingleton<IModePackageValidator, ModePackageValidator>();
        services.AddSingleton<ExtensionManifestValidator>();
        services.AddSingleton<IExtensionSourceTransport, GitExtensionSourceTransport>();
        services.AddSingleton<INativePluginProcessFactory, NativePluginProcessFactory>();
        services.AddSingleton<NativePluginRuntime>();
        services.AddSingleton<ExtensionManager>();
        services.AddSingleton<PluginToolRuntime>();
        services.AddSingleton<IVersionedSettingsStore, VersionedAtomicSettingsStore>();
        services.AddSingleton<SpaceRegistry>(provider => new SpaceRegistry(provider.GetRequiredService<IVersionedSettingsStore>()));
        services.AddSingleton<IUpdatePreferenceStore, VersionedUpdatePreferenceStore>();
        services.AddSingleton(new Func<InstallationInfo>(WindowsInstallationDetector.DetectInstallationSource));
        services.AddSingleton(new Func<string>(CurrentExecutableVersion));
        // Documented override point: channel URLs stay on the placeholder template until product
        // configuration supplies real release-feed endpoints; the Settings Updates section reports
        // the not-yet-configured state honestly while the placeholder remains in place.
        services.AddSingleton<DirectUpdateOptions>(provider => new DirectUpdateOptions
        {
            StableUrl = DirectUpdateOptions.PlaceholderChannelTemplate,
            PreviewUrl = DirectUpdateOptions.PlaceholderChannelTemplate,
            DevelopmentUrl = DirectUpdateOptions.PlaceholderChannelTemplate,
            DataDirectory = provider.GetRequiredService<IAppPaths>().DataDirectory,
        });
        services.AddHttpClient(HavenDirectUpdateProvider.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Haven-Updates/1.0");
        });
        services.AddSingleton<HavenDirectUpdateProvider>(provider => new HavenDirectUpdateProvider(
            provider.GetRequiredService<DirectUpdateOptions>(),
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(HavenDirectUpdateProvider.HttpClientName)));
        services.AddSingleton<StoreUpdateProvider>();
        // Rolling lane (optional, configured by environment — see docs/development/rolling-updates.md):
        // HAVEN_UPDATE_GITHUB_REPO=owner/private-repo plus a pinned signing public key
        // (HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PATH) selects the signed GitHub provider for direct installs.
        // The GitHub token is read at request time from the credential store (IProviderSecretStore,
        // provider "github-updates", secret "rolling-token") and is never persisted by the update code.
        services.AddSingleton<GitHubRollingOptions>(provider => new GitHubRollingOptions
        {
            DataDirectory = provider.GetRequiredService<IAppPaths>().DataDirectory,
            Repository = NonBlankEnvironmentVariable("HAVEN_UPDATE_GITHUB_REPO"),
            SigningPublicKeyPem = LoadPinnedSigningPublicKey(),
            AccessTokenProvider = async cancellationToken =>
            {
                var secrets = provider.GetService<IProviderSecretStore>();
                if (secrets is null) return null;
                try { return await secrets.GetAsync("github-updates", "rolling-token", cancellationToken).ConfigureAwait(false); }
                catch (PlatformNotSupportedException) { return null; }
            },
            CurrentBuildProvider = () =>
            {
                var (version, build, _) = RollingUpdateProbe.CurrentBuildInfo();
                return (version, build);
            },
        });
        services.AddHttpClient(GitHubRollingUpdateProvider.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromMinutes(5);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Haven-Rolling-Updates/1.0");
        });
        services.AddSingleton<GitHubRollingUpdateProvider>(provider => new GitHubRollingUpdateProvider(
            provider.GetRequiredService<GitHubRollingOptions>(),
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(GitHubRollingUpdateProvider.HttpClientName)));
        services.AddSingleton<IReadOnlyDictionary<InstallationSource, IUpdateProvider>>(provider => new Dictionary<InstallationSource, IUpdateProvider>
        {
            [InstallationSource.MicrosoftStore] = provider.GetRequiredService<StoreUpdateProvider>(),
            [InstallationSource.DirectInstall] = provider.GetRequiredService<GitHubRollingOptions>().IsConfigured
                ? provider.GetRequiredService<GitHubRollingUpdateProvider>()
                : provider.GetRequiredService<HavenDirectUpdateProvider>(),
        });
        services.AddSingleton<IRollingUpdateLauncher>(provider =>
        {
            var entryPath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Haven");
            var baseDirectory = Path.GetDirectoryName(Path.GetFullPath(entryPath)) ?? AppContext.BaseDirectory;
            var installRoot = RollingPlatform.ResolveInstallRoot(entryPath, NonBlankEnvironmentVariable("HAVEN_INSTALL_ROOT"));
            var updaterPath = RollingUpdateLauncher.FindUpdaterExecutable(baseDirectory)
                ?? Path.Combine(baseDirectory, OperatingSystem.IsWindows() ? "Haven.Updater.exe" : "Haven.Updater");
            var bundledKey = Path.Combine(installRoot, "tools", "update-signing-public.pem");
            return new RollingUpdateLauncher(new RollingUpdateLaunchOptions(
                DataDirectory: provider.GetRequiredService<IAppPaths>().DataDirectory,
                UpdaterExecutablePath: updaterPath,
                InstallRoot: installRoot,
                SigningPublicKeyPath: NonBlankEnvironmentVariable("HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PATH")
                    ?? (File.Exists(bundledKey) ? bundledKey : null)));
        });
        services.AddSingleton<UpdateOrchestrator>(provider => new UpdateOrchestrator(
            provider.GetRequiredService<Func<InstallationInfo>>(),
            provider.GetRequiredService<IReadOnlyDictionary<InstallationSource, IUpdateProvider>>(),
            provider.GetRequiredService<IUpdatePreferenceStore>(),
            provider.GetRequiredService<Func<string>>(),
            provider.GetService<IRollingUpdateLauncher>()));
        services.AddSingleton<IUpdateService>(provider => provider.GetRequiredService<UpdateOrchestrator>());
        services.AddHttpClient(OpenStreetMapService.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(OpenStreetMapService.UserAgent);
        });
        services.AddSingleton<IMapsSavedPlaceStore, MapsSavedPlaceStore>();
        services.AddSingleton<IFormsSubmissionStore, DataWorkbookFormsSubmissionStore>();
        services.AddSingleton<OsmRasterTileSource>();
        services.AddSingleton<ITileSource>(provider => provider.GetRequiredService<OsmRasterTileSource>());
        services.AddSingleton<OsrmRoutingService>();
        services.AddSingleton<IMapService, OpenStreetMapService>();
        services.AddSingleton<Haven.Application.Play.PlaySessionService>();
        services.AddSingleton<IApplicationLifecycle, ApplicationLifecycleService>();
        services.AddSingleton<ISingleInstanceService, SingleInstanceService>();
        return services;
    }

    /// <summary>
    /// Reads the entry assembly's informational version so update comparisons run against the real product version; returns "0.0.0" when no attribute exists.
    /// </summary>
    private static string CurrentExecutableVersion()
    {
        var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(version) ? "0.0.0" : version!;
    }

    private static string? NonBlankEnvironmentVariable(string name)
    {
        var value = Environment.GetEnvironmentVariable(name)?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Loads the pinned rolling-manifest signing public key from <c>HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PATH</c>
    /// (preferred) or <c>HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PEM</c> (with literal <c>\n</c> escapes expanded).
    /// Returns <c>null</c> when neither is set — the rolling lane then stays unconfigured and fail-closed.
    /// Public keys are configuration, not secrets, but private key material must never be placed in either variable.
    /// </summary>
    internal static string? LoadPinnedSigningPublicKey()
    {
        var path = NonBlankEnvironmentVariable("HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PATH");
        if (path is not null && File.Exists(path)) return File.ReadAllText(path);
        var pem = NonBlankEnvironmentVariable("HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PEM");
        return pem?.Replace("\\n", "\n", StringComparison.Ordinal);
    }
}

