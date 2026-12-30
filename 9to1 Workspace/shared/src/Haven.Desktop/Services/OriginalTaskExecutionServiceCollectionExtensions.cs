using Haven.Application;
using Haven.Browser;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>The SAME maintained Desktop business registrations, shared by the normal
/// App and explicit local Task console. Configuration grants no model, workspace,
/// Home approval or canonical Task authority.</summary>
public static class OriginalTaskExecutionServiceCollectionExtensions
{
    public static IServiceCollection AddHavenOriginalTaskExecutionServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(item => item.ServiceType == typeof(Registration))) return services;
        Type[] owners = [typeof(ChatSessionService), typeof(AgentTaskRuntimeService),
            typeof(WorkspaceToolRuntime), typeof(ComputerToolRuntime), typeof(BrowserToolRuntime),
            typeof(AutomationToolRuntime), typeof(BrowserSessionService), typeof(OriginalSpaceRequestPolicySource),
            typeof(IOriginalSpaceRequestPolicySource)];
        if (services.Any(item => owners.Contains(item.ServiceType)))
            throw new InvalidOperationException("The original Task execution services must be configured once before building their provider.");
        services.AddSingleton<BrowserSessionService>();
        services.AddSingleton<BrowserDataService>();
        services.AddSingleton<BrowserNavigationPolicy>();
        services.AddSingleton<IBrowserNavigationPolicy>(provider => provider.GetRequiredService<BrowserNavigationPolicy>());
        services.AddSingleton<BrowserAutomationStore>();
        services.AddSingleton<IBrowserAutomationStore>(provider => provider.GetRequiredService<BrowserAutomationStore>());
        if (OperatingSystem.IsLinux())
        {
            // Configuration only: both owners consume this exact canonical directory.
            // Registration only configures the one child root; creation waits for the genuine
            // issued transport plan. It never changes existing permissions or grants Files/Home authority.
            Type[] downloads = [typeof(LinuxOriginalDownloadDirectory),
                typeof(Haven.Infrastructure.Native.Linux.BrowserOriginalNativeDownloadPhysicalOwner),
                typeof(IBrowserOriginalNativeDownloadPhysicalOwner), typeof(IBrowserOriginalDownloadFilesPhysicalOwner)];
            if (services.Any(item => downloads.Contains(item.ServiceType)))
                throw new InvalidOperationException("Configure the original Linux Browser download owner once.");
            services.AddSingleton(provider =>
            {
                var paths = provider.GetRequiredService<IAppPaths>();
                var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var root = Path.GetFullPath(string.IsNullOrWhiteSpace(profile)
                    ? Path.Combine(paths.DataDirectory, "Downloads") : Path.Combine(profile, "Downloads", "Haven"));
                return new LinuxOriginalDownloadDirectory(root, Path.GetDirectoryName(root)
                    ?? throw new InvalidOperationException("The configured Linux download root has no bounded parent."));
            });
            services.AddSingleton(provider => new Haven.Infrastructure.Native.Linux.BrowserOriginalNativeDownloadPhysicalOwner(
                provider.GetRequiredService<LinuxOriginalDownloadDirectory>().Path,
                provider.GetRequiredService<LinuxOriginalDownloadDirectory>().Parent));
            services.AddSingleton<IBrowserOriginalNativeDownloadPhysicalOwner>(provider =>
                provider.GetRequiredService<Haven.Infrastructure.Native.Linux.BrowserOriginalNativeDownloadPhysicalOwner>());
            services.AddSingleton<IBrowserOriginalDownloadFilesPhysicalOwner>(provider =>
                provider.GetRequiredService<Haven.Infrastructure.Native.Linux.BrowserOriginalNativeDownloadPhysicalOwner>());
            services.AddSingleton(provider => new BrowserDownloadTransport(
                provider.GetRequiredService<IBrowserNavigationPolicy>(),
                provider.GetRequiredService<LinuxOriginalDownloadDirectory>().Path,
                provider.GetRequiredService<IBrowserOriginalNativeDownloadPhysicalOwner>()));
            Type[] boardWrites = [typeof(Haven.Infrastructure.Native.Linux.FilesOriginalBoardDocumentPhysicalOwner),
                typeof(IFilesOriginalBoardDocumentPhysicalOwner)];
            if (services.Any(item => boardWrites.Contains(item.ServiceType)))
                throw new InvalidOperationException("Configure the original Linux Files board-document physical owner once.");
            services.AddSingleton<Haven.Infrastructure.Native.Linux.FilesOriginalBoardDocumentPhysicalOwner>();
            services.AddSingleton<IFilesOriginalBoardDocumentPhysicalOwner>(provider =>
                provider.GetRequiredService<Haven.Infrastructure.Native.Linux.FilesOriginalBoardDocumentPhysicalOwner>());
        }
        else services.AddSingleton<BrowserDownloadTransport>();
        services.AddSingleton<BrowserBackgroundPageLoader>();
        services.AddSingleton(provider => new BrowserAutomationService(
            provider.GetRequiredService<BrowserSessionService>(),
            provider.GetRequiredService<IBrowserNavigationPolicy>(),
            provider.GetRequiredService<IBrowserAutomationStore>(),
            provider.GetRequiredService<BrowserDownloadTransport>(),
            provider.GetRequiredService<BrowserBackgroundPageLoader>()));
        services.AddSingleton(provider => new SafeModeBrowserAutomationService(
            provider.GetRequiredService<BrowserAutomationService>(),
            provider.GetRequiredService<IProductionDiagnostics>()));
        services.AddSingleton(provider => new BrowserNativeDownloadAutomationService(
            provider.GetRequiredService<SafeModeBrowserAutomationService>(),
            provider.GetRequiredService<IBrowserNavigationPolicy>(),
            provider.GetRequiredService<IBrowserAutomationStore>()));
        services.AddSingleton<IBrowserAutomationService>(provider => provider.GetRequiredService<BrowserNativeDownloadAutomationService>());
        services.AddSingleton<IBrowserNativeDownloadService>(provider => provider.GetRequiredService<BrowserNativeDownloadAutomationService>());
        services.AddSingleton<IBrowserToolService>(provider => provider.GetRequiredService<BrowserSessionService>());
        services.AddSingleton<BrowserCompletionService>();
        services.AddSingleton<IWebToolService>(_ => new Haven.Infrastructure.WebHttpToolService());
        services.AddSingleton<BrowserToolRuntime>();
        services.AddSingleton<BoardsToolRuntime>();
        services.AddSingleton<AutomationToolRuntime>();
        services.AddSingleton<CapabilityPreflightService>();
        services.AddSingleton<TerminalCommandActivityHub>();
        services.AddSingleton<ToolOutputArchive>();
        services.AddSingleton<WorkspaceToolRuntime>();
        services.AddSingleton<IComputerUseAdmission, HomeComputerUseAdmission>();
        services.AddSingleton<DulcheExecutionPolicyService>();
#if !ANDROID
        if (OperatingSystem.IsLinux())
        {
            services.AddSingleton<IPlatformToolProvider, DulcheSandboxProvider>();
            services.AddSingleton<DulcheRitzProvider>();
            services.AddSingleton<IPlatformToolProvider>(provider => provider.GetRequiredService<DulcheRitzProvider>());
            services.AddSingleton<IPlatformToolProvider, BlitzLiveEngine>();
        }
        services.AddSingleton<PlatformToolRuntime>();
#endif
        services.AddSingleton<ComputerToolRuntime>(provider => new(
            provider.GetRequiredService<IComputerToolService>(),
            provider.GetRequiredService<IComputerUseSessionController>(),
            provider.GetRequiredService<IComputerUseAdmission>()));
        services.AddSingleton(provider => new DualModelService(provider.GetRequiredService<IOllamaClient>(), provider.GetRequiredService<IExecutionEventSink>()));
        services.AddSingleton(provider => new JudgeService(new TrainingJudgeAdapter(provider.GetRequiredService<IOllamaClient>()), provider.GetRequiredService<IExecutionEventSink>()));
        services.AddSingleton<OriginalSpaceRequestPolicySource>(provider => new(provider));
        services.AddSingleton<IOriginalSpaceRequestPolicySource>(provider => provider.GetRequiredService<OriginalSpaceRequestPolicySource>());
        services.AddSingleton<ChatSessionService>(provider =>
        {
            var actualChat = new ChatSessionService(
            provider.GetRequiredService<IConversationRepository>(),
            provider.GetRequiredService<IProviderModelClient>(),
            provider.GetRequiredService<CapabilityPreflightService>(),
            provider.GetRequiredService<IConversationSafetyService>(),
            provider.GetRequiredService<WorkspaceToolRuntime>(),
            provider.GetRequiredService<ComputerToolRuntime>(),
            provider.GetRequiredService<BrowserToolRuntime>(),
            provider.GetRequiredService<AutomationToolRuntime>(),
            mcpTools: provider.GetRequiredService<McpToolRuntime>(),
            calendarTools: provider.GetRequiredService<CalendarConnectionToolRuntime>(),
            pluginTools: provider.GetRequiredService<PluginToolRuntime>(),
            executionEvents: provider.GetRequiredService<IExecutionEventSink>(),
            recovery: provider.GetRequiredService<AutonomousRecoveryService>(),
            remediations: provider.GetRequiredService<RemediationCoordinator>(),
            personalities: provider.GetRequiredService<ModelPersonalityService>(),
            modelPermissions: provider.GetRequiredService<ModelPermissionEvaluator>(),
            defaultProviders: provider.GetRequiredService<IDefaultProviderStore>(),
            checkpoints: provider.GetRequiredService<CheckpointService>(),
            projectInstructionFiles: provider.GetRequiredService<IProjectInstructionSource>(),
            memorySource: provider.GetRequiredService<IMemoryQuerySource>(),
            taskCoordinator: provider.GetRequiredService<TaskExecutionCoordinator>(),
            taskToolOwner: provider.GetRequiredService<ITaskRunToolActionOwner>(),
            taskProviderContextCapture: provider.GetRequiredService<ITaskRunProviderContextCapture>(),
            taskCloudPermissionRemediation: provider.GetRequiredService<TaskRunCloudPermissionRemediationOwner>(),
            reasoningSelection: provider.GetService<IChatReasoningSelectionReader>());
            actualChat.BindOriginalSpacePolicySource(provider.GetRequiredService<IOriginalSpaceRequestPolicySource>());
#if !ANDROID
            actualChat.BindChatTeamCatalogue(new global::Haven.Desktop.Views.Pages.Chat.HavenChatTeamCatalogue());
#endif
            actualChat.BindChatCapabilityRegistry(provider.GetRequiredService<CapabilityRegistryService>());
            if (provider.GetService<IChatModelPreferencesReader>() is { } preferences)
                actualChat.BindModelPreferences(preferences);
            if (provider.GetService<IChatCompactionPolicyReader>() is { } compaction)
                actualChat.BindCompactionPolicy(compaction);
            actualChat.BindConversationApprovalPolicies(provider.GetRequiredService<ConversationApprovalPolicyService>());
            actualChat.BindBoardsToolRuntime(provider.GetRequiredService<BoardsToolRuntime>());
#if !ANDROID
            actualChat.BindPlatformTools(provider.GetRequiredService<PlatformToolRuntime>());
#endif
            return actualChat;
        });
        services.AddSingleton<AgentTaskRuntimeService>();
        services.AddSingleton(new Registration());
        return services;
    }
    private sealed record LinuxOriginalDownloadDirectory(string Path, string Parent);
    private sealed class Registration { }
}

