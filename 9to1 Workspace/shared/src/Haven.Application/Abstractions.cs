/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/Abstractions.cs, in the Application layer, which coordinates use cases through abstractions without owning platform details.
 * What: This file owns IConversationRepository, IContainerRepository, IContainerResourceRepository, ICatalogRepository, IWorkspaceStateRepository, IProjectIntelligenceService, ProjectDiscoveryItem, IAutomationRepository, ITrainingRepository, IOllamaClient, GenerationOptions, OllamaChatRequest, OllamaMessage, OllamaToolDefinition, OllamaToolCall, OllamaToolTurn, OllamaToolRequest, OllamaToolResponse, IWorkspaceToolService, IComputerToolService, IBrowserToolService, ProcessRequest, ProcessResult, ILegacyStateMigrator, LegacyMigrationResult, IModeRegistry, IModeUsageRepository, IPinRepository, ISurfaceRouter, IModeIntentRouter, IActivityLogRepository, IConversationMoveRepository, ICompanionDockService, IBrowserTabHostManager, IPlatformShellService, IAppDiagnostics, IAppCommandRegistry, IAppDatabase, IAppPaths. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The implementation depends on interfaces so policy remains testable and platform-specific details can be replaced.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Net.Sockets;
using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Defines the conversation repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IConversationRepository
{
    Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken);
    async Task<IReadOnlyList<Conversation>> GetRecentInScopeAsync(ConversationScope scope, int limit, CancellationToken cancellationToken)
    {
        var rows = await GetRecentAsync(scope.Mode, limit, cancellationToken).ConfigureAwait(false);
        return rows.Where(scope.Matches).Take(limit).ToArray();
    }
    Task<IReadOnlyList<Conversation>> GetBySpaceAsync(Guid spaceId, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This conversation store does not support Space membership queries.");
    /// <summary>Legacy general Chat rows with no Space membership. Implementations must apply
    /// the null membership and Chat scope predicates before LIMIT; this does not assign them.</summary>
    Task<IReadOnlyList<Conversation>> GetUnassignedGeneralChatsAsync(int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This conversation store does not support unassigned Chat history queries.");
    Task DetachSpaceAsync(Guid spaceId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This conversation store does not support Space membership mutation.");
    Task<IReadOnlyList<Conversation>> GetArchivedAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Conversation>>([]);
    Task<Conversation?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(Guid conversationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatMessage>> GetContextMessagesAsync(Guid conversationId, CancellationToken cancellationToken) => GetMessagesAsync(conversationId, cancellationToken);
    Task UpsertConversationAsync(Conversation conversation, CancellationToken cancellationToken);
    Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken);
    /// <summary>Updates only the display/recovery metadata of one existing message on the
    /// current branch. Never changes content, role, identity or compaction state. Repositories
    /// that do not implement metadata updates keep the preserved default no-op.</summary>
    Task UpdateMessageMetadataAsync(Guid conversationId, Guid messageId, string? metadataJson,
        CancellationToken cancellationToken) => Task.CompletedTask;
    Task DeleteMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This conversation store does not support deleting individual messages.");
    Task MarkMessagesCompactedAsync(Guid conversationId, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<IReadOnlyList<ConversationContextEntry>> GetContextEntriesAsync(Guid conversationId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ConversationContextEntry>>([]);
    Task AddContextEntryAsync(ConversationContextEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>
    /// Deletes one persisted context entry scoped to the conversation. CompactSummary entries are protected because
    /// they carry continuity required by future turns, so implementations must return false without deleting them;
    /// unknown ids also return false rather than throwing.
    /// </summary>
    Task<bool> DeleteContextEntryAsync(Guid conversationId, Guid entryId, CancellationToken cancellationToken) => Task.FromResult(false);
    Task DeleteConversationAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the container repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IContainerRepository
{
    Task<IReadOnlyList<ContainerDefinition>> GetByModeAsync(HavenMode mode, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContainerDefinition>> GetArchivedByModeAsync(HavenMode mode, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ContainerDefinition>>([]);
    Task UpsertAsync(ContainerDefinition item, CancellationToken cancellationToken);
    Task<Lesson> CreateSubjectAsync(ContainerDefinition subject, CancellationToken cancellationToken);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
    Task DeleteAndDetachConversationsAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<Lesson>> GetLessonsAsync(Guid subjectId, CancellationToken cancellationToken);
    Task UpsertLessonAsync(Lesson lesson, CancellationToken cancellationToken);
    Task DeleteLessonAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the container resource repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IContainerResourceRepository
{
    Task<IReadOnlyList<ContainerResource>> GetByContainerAsync(Guid containerId, CancellationToken cancellationToken);
    Task<ContainerResource> AddAsync(Guid containerId, string sourcePath, CancellationToken cancellationToken);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
    string GetStoredPath(ContainerResource resource);
    Task<string> BuildPromptContextAsync(Guid containerId, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the catalog repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface ICatalogRepository
{
    Task<IReadOnlyList<AgentDefinition>> GetAgentsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentDefinition>> GetAllAgentsAsync(CancellationToken cancellationToken) => GetAgentsAsync(cancellationToken);
    
    Task<IReadOnlyList<PromptDefinition>> GetPromptsAsync(CancellationToken cancellationToken);
    Task UpsertAgentAsync(AgentDefinition agent, CancellationToken cancellationToken);
    
    Task UpsertPromptAsync(PromptDefinition prompt, CancellationToken cancellationToken);
    Task SetAgentEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken);
    
    Task SetPromptEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken);
    Task DeleteCustomAgentAsync(Guid id, CancellationToken cancellationToken);
    
    Task DeleteCustomPromptAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>Persists the authoritative Capability Registry independently of obsolete Plugin records.</summary>
public interface ICapabilityRepository
{
    Task<IReadOnlyList<CapabilityDefinition>> GetCapabilitiesAsync(CancellationToken cancellationToken);
    Task UpsertCapabilityAsync(CapabilityDefinition capability, CancellationToken cancellationToken);
    Task SetCapabilityEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken);
    Task DeleteCustomCapabilityAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>Persists durable Agent run history independently of Chat history.</summary>
public interface IAgentRunRepository
{
    Task UpsertAsync(AgentRun run, CancellationToken cancellationToken);
    Task<AgentRun?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentRun>> GetRecentAsync(int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentRun>> GetByAgentAsync(Guid agentId, int limit, CancellationToken cancellationToken);
}

/// <summary>Persists and searches the extensible Generative UI Template Registry.</summary>
public interface IGenUiTemplateRepository
{
    Task<GenUiTemplateDefinition?> GetByKeyAsync(string key, CancellationToken cancellationToken);
    Task<IReadOnlyList<GenUiTemplateDefinition>> SearchAsync(
        string query,
        CapabilityPlatform platform,
        string? compatibleAppKey,
        int limit,
        CancellationToken cancellationToken);
    Task UpsertAsync(GenUiTemplateDefinition template, CancellationToken cancellationToken);
    Task DeleteCustomAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the workspace state repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IWorkspaceStateRepository
{
    Task<IReadOnlyList<ReusableTaskDefinition>> GetReusableTasksAsync(Guid? containerId, CancellationToken cancellationToken);
    Task UpsertReusableTaskAsync(ReusableTaskDefinition macro, CancellationToken cancellationToken);
    Task DeleteReusableTaskAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkspaceVersion>> GetVersionsAsync(Guid? containerId, string? relativePath, int limit, CancellationToken cancellationToken);
    Task AddVersionAsync(WorkspaceVersion version, CancellationToken cancellationToken);
    Task<IReadOnlyList<DecisionRecord>> GetDecisionsAsync(Guid containerId, CancellationToken cancellationToken);
    Task UpsertDecisionAsync(DecisionRecord decision, CancellationToken cancellationToken);
    Task DeleteDecisionAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the project intelligence service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IProjectIntelligenceService
{
    Task<IReadOnlyList<ProjectDiscoveryItem>> ScanAsync(string root, CancellationToken cancellationToken);
    Task<ProjectStateSnapshot> GetStateAsync(string root, CancellationToken cancellationToken);
    Task<ReleaseRiskReport> ForecastReleaseRiskAsync(string root, CancellationToken cancellationToken);
    Task<string> FindIntentMatchesAsync(string root, string intent, CancellationToken cancellationToken);
    Task<ProcessResult> RunBuildAsync(string root, CancellationToken cancellationToken);
    Task<ProcessResult> RunTestsAsync(string root, CancellationToken cancellationToken);
    Task<ProcessResult> InitializeGitAsync(string root, CancellationToken cancellationToken);
    Task<ProcessResult> ConnectGitRemoteAsync(string root, string remoteUrl, CancellationToken cancellationToken);
    Task<ProjectSourceControlSnapshot> GetSourceControlAsync(string root, CancellationToken cancellationToken);
    Task<ProjectSourceControlSnapshot> StageAsync(string root, string relativePath, CancellationToken cancellationToken);
    Task<ProjectSourceControlSnapshot> UnstageAsync(string root, string relativePath, CancellationToken cancellationToken);
    Task<ProjectSourceControlSnapshot> CheckoutBranchAsync(string root, string branchName, CancellationToken cancellationToken);
    Task<ProjectSourceControlSnapshot> CreateStashAsync(string root, string message, CancellationToken cancellationToken);
    Task<ProjectSourceControlSnapshot> ApplyStashAsync(string root, string stashReference, CancellationToken cancellationToken);
    Task<ProcessResult> RunBugTimeMachineAsync(string root, string reproductionCommand, CancellationToken cancellationToken);
    Task LaunchEditorAsync(string root, CancellationToken cancellationToken);
    Task LaunchTerminalAsync(string root, CancellationToken cancellationToken);
    Task LaunchLocalServerAsync(string root, CancellationToken cancellationToken);
}

/// <summary>
/// Represents project discovery item and keeps its related state and behavior together.
/// </summary>
public sealed record ProjectDiscoveryItem(string Name, string RootPath, string EntryPath, string Kind, string Category);

/// <summary>
/// Defines the automation repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IAutomationRepository
{
    Task<IReadOnlyList<AutomationDefinition>> GetAllAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AutomationDefinition>> GetDueAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task UpsertAsync(AutomationDefinition automation, CancellationToken cancellationToken);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> TryAcquireLeaseAsync(Guid automationId, string leaseToken, DateTimeOffset leaseUntil, CancellationToken cancellationToken);
    Task CompleteRunAsync(AutomationRun run, DateTimeOffset? nextRunAt, CancellationToken cancellationToken);
    Task<IReadOnlyList<AutomationRun>> GetRunsAsync(Guid automationId, int limit, CancellationToken cancellationToken);
}

/// <summary>
/// The durable wait/approval continuation half of the Automation run store. It is a separate capability
/// rather than a member of <see cref="IAutomationRepository"/> because a Run that waits must persist its
/// continuation and release the execution resource, and a store that cannot do that must not appear to
/// support durable waits. Spec: Wait/Delay MUST be durable and a restart must resume a valid waiting Run
/// from persisted state without repeating already-committed side effects.
/// </summary>
public interface IAutomationRunContinuationStore
{
    /// <summary>Persists a Run that has released its execution resource while it waits, awaits approval
    /// or awaits a bounded retry, keeping its pinned revision, node execution states and continuation
    /// recoverable. This never advances the definition's schedule or clears its lease.</summary>
    Task SuspendRunAsync(AutomationRun run, CancellationToken cancellationToken);

    /// <summary>Reads Runs whose persisted wait has become due so the owning runtime can resume them from
    /// the continuation instead of restarting the graph from the beginning.</summary>
    Task<IReadOnlyList<AutomationRun>> GetResumableRunsAsync(DateTimeOffset now, int limit,
        CancellationToken cancellationToken);
}

/// <summary>
/// Defines the training repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface ITrainingRepository
{
    Task UpsertRunAsync(TrainingRun run, CancellationToken cancellationToken);
    Task<TrainingRun?> GetRunAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<TrainingRun>> GetRecentRunsAsync(int limit, CancellationToken cancellationToken);
    Task DeleteRunAsync(Guid id, CancellationToken cancellationToken);
    Task UpsertAttemptAsync(TrainingAttempt attempt, CancellationToken cancellationToken);
    Task<IReadOnlyList<TrainingAttempt>> GetAttemptsAsync(Guid runId, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the ollama client contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IOllamaClient
{
    /// <summary>The actual transport endpoint; unknown endpoints never establish device locality.</summary>
    Uri? TransportEndpoint => null;
    /// <summary>Trusted transport rejects redirects and bypasses proxies for local endpoints.</summary>
    bool IsDeviceLocalTransportVerified => false;
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken);
    IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken);
    Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken);
    Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken);
    Task PullModelAsync(string model, IProgress<double>? progress, CancellationToken cancellationToken) => Task.FromException(new NotSupportedException("This model provider does not support model installation."));
    Task DeleteModelAsync(string model, CancellationToken cancellationToken) => Task.FromException(new NotSupportedException("This model provider does not support model removal."));
}

/// <summary>Ordinary Chat can present a settled transport failure with Retry.
/// A failed write, cancellation, incomplete frame or failed cleanup is still a fault.</summary>
public interface IOrdinaryProviderStream
{
    IAsyncEnumerable<string> StreamOrdinaryAsync(OllamaChatRequest request,
        Action<HttpRequestException> unavailable, CancellationToken cancellationToken);
}

/// <summary>Narrow, typed classification for the ACTUAL model-provider discovery transport
/// boundary. Only a demonstrably expected provider condition - a concrete non-success HTTP
/// status or a real transport-level connectivity failure - is an availability observation.
/// Serialization/parse faults, invariant/programmer faults and cancellation are never
/// availability and keep their existing refusal and retirement semantics. The canonical
/// shared Dulche/default runtime owns the same distinction through
/// <c>DulcheErrorCode.ProviderUnavailable</c> at its own typed boundary; the current direct
/// provider-client route is a baseline that remains that wider, still-open gate.</summary>
public static class ModelProviderDiscoveryAvailability
{
    /// <summary>True only for an actual provider connectivity or HTTP-status failure. The
    /// exact exception instance is preserved as the caller's reported degraded cause.</summary>
    public static bool IsExpectedUnavailable(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is not HttpRequestException http) return false;
        return http.StatusCode is not null || HasTransportCause(http);
    }

    private static bool HasTransportCause(Exception error)
    {
        for (var cause = error.InnerException; cause is not null; cause = cause.InnerException)
            if (cause is SocketException) return true;
        return false;
    }
}

/// <summary>
/// A structured delta from a streaming chat response that can contain
/// content and/or thinking tokens.
/// </summary>
public sealed record ChatDelta(string? Content = null, string? Thinking = null);

/// <summary>
/// Represents generation options and keeps its related state and behavior together.
/// </summary>
public sealed record GenerationOptions(double Temperature = 0.7, int ContextLimit = 32768, int ActionLimit = 24)
{
    // Live presentation receipt only. It is never part of a provider payload,
    // a saved model configuration or a grant to resolve an attachment.
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatInlineInput? InlineInput { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ChatActionMode? ChatToolScope { get; init; }

    /// <summary>Optional response budget for a bounded app turn. Independent of context capacity.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? OutputTokenLimit { get; init; }

    // Live envelope only. Keep a provider's implicit output allocation within
    // this exact prompt's remaining room without persisting it as a preference.
    [System.Text.Json.Serialization.JsonIgnore]
    public int? RemainingOutputWindow { get; internal init; }

    public static int ResolveOutputBudget(GenerationOptions? options, int fallback, int ceiling = int.MaxValue)
    {
        var requested = options?.OutputTokenLimit is > 0 and var limit ? limit : fallback;
        return Math.Min(requested, Math.Min(ceiling, options?.RemainingOutputWindow ?? int.MaxValue));
    }

    // Live host checks only. A captured profile ID never supplies authority.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpectedModelProfile { get; init; }

    // A live numeric ceiling for this exact catalogue identity. Only a
    // profile read can replace a cloud estimate, never a measured limit.
    [System.Text.Json.Serialization.JsonIgnore]
    internal (ModelProviderIdentity Model, int Limit)? CloudContextBudget { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ProfileRepetitionPenalty { get; init; }

    /// <summary>Outcome selected for this request. An effort hint is never
    /// a tool grant, a provider override or permission for background effects.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModelOutcome? RequestedOutcome { get; init; }
    public IReadOnlyList<string>? TranslationTargets { get; init; }

    // A foreground send can invite the real local Chat owner to evaluate its
    // preference. Never persisted as a durable authorisation or used on replay.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OfferChatSpaceMemory { get; init; }

    /// <summary>Canonical selected AgentDefinition identity, captured for this send's
    /// Specialist adapter selection. Null selects the model default; this grants no authority.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SpecialistId { get; init; }

    /// <summary>Immutable history owned by the original ordinary Temporary Chat. This live
    /// data is neither a preference nor a durable/wire request or an authority grant.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TemporaryConversationContext? OriginalTemporaryContext { get; init; }

    /// <summary>Original current Home/Space policy guard; never serialized as authority.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IOriginalSpacePolicyDispatchGuard? OriginalSpacePolicy { get; init; }
    /// <summary>Cold requests cannot silently lose a required live Space policy capture.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireOriginalSpacePolicy { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public OriginalSpacePolicyLineage? RequestedSpacePolicyLineage { get; init; }
    /// <summary>Restrictive digest only. A cold request still needs the SAME current original
    /// source to read/revalidate its actual data; this value is never a resource grant.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedSpaceContextSha256 { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public IOriginalPrivateContextDispatchGuard? OriginalPrivateContext { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ReviewedDocumentTurn? ReviewedDocument { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireReviewedDocument { get; init; }
    /// <summary>Cold serialized requests cannot silently lose their private context guard.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireOriginalPrivateContext { get; init; }
    /// <summary>Optional request restrictions intersect central routing policy. True grants nothing;
    /// null preserves existing behavior. Captured in the original request for continuation/recovery.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModelRequestRoutingConstraints? RequestedRoutingConstraints { get; init; }
    /// <summary>Optional context restrictions intersect the existing source policy. False skips
    /// persistent-memory reads; true issues no source/actor permission; null preserves prior behavior.
    /// Captured with the original request for continuation/recovery.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModelRequestContextConstraints? RequestedContextConstraints { get; init; }
    /// <summary>Optional exact concrete tool selection only removes fresh maintained definitions.
    /// Null preserves legacy behavior; names create no resource or action permission.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModelRequestToolSelectionConstraints? RequestedToolSelectionConstraints { get; init; }
    /// <summary>Live source-issued input only. Durable requests keep their restrictive
    /// requirement, never serialize a memory permission/resource object.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IChatOriginalPersistentMemoryInput? OriginalPersistentMemoryInput { get; init; }
    /// <summary>Live approved saved attachment selection; never restored from serialized metadata.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IChatOriginalAttachmentInput? OriginalAttachmentInput { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ChatOriginalAttachmentLineage? RequestedOriginalAttachmentLineage { get; init; }
    // Durable source-selected observations only. A fresh live issuer is mandatory on recovery.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ChatOriginalPersistentMemoryLineage? RequestedPersistentMemoryLineage { get; init; }
}

public sealed record ModelRequestRoutingConstraints(bool? AllowCloud = null, bool? AllowFallback = null)
{
    /// <summary>False also excludes remote Mesh providers labelled local.
    /// A true value never supplies pairing, provider or disclosure authority.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowMesh { get; init; }

    public bool PermitsProvider(string providerId) => AllowMesh != false ||
        !string.Equals(providerId, MeshRemoteModelProvider.MeshProviderId, StringComparison.OrdinalIgnoreCase);
}

public sealed record ModelRequestContextConstraints(bool? AllowPersistentMemoryRead = null)
{
    /// <summary>Require a SAME live scoped input before reading persistent memory.
    /// False preserves legacy source policy; true grants nothing. Cold restore without
    /// a fresh original input refuses rather than falling back to a global source.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireOriginalPersistentMemoryInput { get; init; }
}

/// <summary>
/// Represents ollama chat request and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaChatRequest(
    string Model,
    IReadOnlyList<OllamaMessage> Messages,
    EffortLevel Effort,
    string? SystemPrompt = null,
    bool EnableTools = false,
    GenerationOptions? Options = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatGenerationRate? GenerationRate { get; init; }
    /// <summary>Only an originating Chat reply may request its selected model's identity.
    /// Does not select a model, grant an action or change a captured Task payload.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IncludeChatModelIdentity { get; internal init; }
    /// <summary>Original canonical Task/Run observation; this does not issue authority.</summary>
    public ProviderExecutionContext? ExecutionContext { get; init; }
    /// <summary>Exact advertised named-reasoning id selected by a shared Home-owned selection source,
    /// carried verbatim to a provider that faithfully supports it. Unset/empty means ordinary
    /// generation and never requires the reasoning port.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningId { get; init; }

    /// <summary>The genuine provider identity the <see cref="ReasoningId"/> was resolved for. The
    /// dispatch layer refuses to forward an explicit reasoning id to a different provider/model, so a
    /// named selection for model A is never silently carried to a fallback B. Unset with an explicit
    /// reasoning id indicates a legacy request; routing then validates against the genuine requested
    /// identity.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningTargetProviderId { get; init; }

    /// <summary>The genuine registered model name (exact, e.g. a native Ollama "qwen:tag") the
    /// <see cref="ReasoningId"/> was resolved for. Never a split provider/model guess.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningTargetModelName { get; init; }
}

/// <summary>
/// Represents ollama message and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaMessage(string Role, string Content, IReadOnlyList<string>? Images = null);

/// <summary>
/// Represents ollama tool definition and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaToolDefinition(
    string Name,
    string Description,
    IReadOnlyDictionary<string, object> Properties,
    IReadOnlyList<string> Required,
    System.Text.Json.JsonElement? InputSchema = null);

/// <summary>
/// Represents ollama tool call and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaToolCall(
    string Name,
    IReadOnlyDictionary<string, System.Text.Json.JsonElement> Arguments,
    string? Id = null);

/// <summary>
/// Represents ollama tool turn and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaToolTurn(
    string Role,
    string Content,
    IReadOnlyList<OllamaToolCall>? ToolCalls = null,
    string? ToolName = null,
    IReadOnlyList<string>? Images = null)
{
    /// <summary>Exact live original provider result correlation. Not a permission,
    /// tool-call source, or replay token. An adapter that supports this contract
    /// must echo the original provider-issued call ID verbatim. Never persist this
    /// live observation in a generic tool checkpoint or reconstruct it on recovery.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OriginalResultCallId { get; internal init; }

    /// <summary>Provider correlation for a regular result in a possibly multi-call batch.
    /// The separate live question receipt remains reserved for an admitted user choice.</summary>
    public string? ToolCallId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal string? SessionArtifact { get; init; }

    // An opaque token only. No provider payload is stored with a turn.
    [System.Text.Json.Serialization.JsonIgnore]
    public object? ProviderTurnKey { get; init; }
}

/// <summary>
/// Represents ollama tool request and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaToolRequest(
    string Model,
    IReadOnlyList<OllamaToolTurn> Messages,
    IReadOnlyList<OllamaToolDefinition> Tools,
    EffortLevel Effort,
    string? SystemPrompt = null,
    GenerationOptions? Options = null)
{
    // Optional original live question transport. These internal-source bindings
    // are not persisted provider payload, permission, or cold recovery authority.
    [System.Text.Json.Serialization.JsonIgnore]
    public OriginalQuestionToolCandidate? OriginalQuestionCandidate { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public OriginalQuestionToolContinuation? OriginalQuestionContinuation { get; internal init; }
    /// <summary>Original interactive Chat only. Does not add a tool or start a pass.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AllowAssistantUpdates { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatGenerationRate? GenerationRate { get; init; }
    /// <summary>Only an originating Chat reply may request its selected model's identity.
    /// Does not select a model, grant an action or change a captured Task payload.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IncludeChatModelIdentity { get; internal init; }
    /// <summary>Original canonical Task/Run observation; this does not issue authority.</summary>
    public ProviderExecutionContext? ExecutionContext { get; init; }
    /// <summary>Exact advertised named-reasoning id selected by a shared Home-owned selection source,
    /// carried verbatim to a provider that faithfully supports it. Unset/empty means ordinary
    /// generation and never requires the reasoning port.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningId { get; init; }

    /// <summary>The genuine provider identity the <see cref="ReasoningId"/> was resolved for. The
    /// dispatch layer refuses to forward an explicit reasoning id to a different provider/model, so a
    /// named selection for model A is never silently carried to a fallback B. Unset with an explicit
    /// reasoning id indicates a legacy request; routing then validates against the genuine requested
    /// identity.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningTargetProviderId { get; init; }

    /// <summary>The genuine registered model name (exact, e.g. a native Ollama "qwen:tag") the
    /// <see cref="ReasoningId"/> was resolved for. Never a split provider/model guess.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningTargetModelName { get; init; }
}

/// <summary>
/// Represents ollama tool response and keeps its related state and behavior together.
/// </summary>
public sealed record OllamaToolResponse(string Content, IReadOnlyList<OllamaToolCall> ToolCalls)
{
    // The actual router can attach its readonly original offer observation.
    // A copied or arbitrary receipt is never sufficient: validate it through
    // the SAME active transport owner against the original request and response.
    [System.Text.Json.Serialization.JsonIgnore]
    public IOriginalQuestionToolOfferReceipt? OriginalQuestionOfferReceipt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public object? ProviderTurnKey { get; init; }
    /// <summary>Only set for an opted-in call with one explicit public assistant
    /// text channel. Never infer this from a reasoning delta or tool data.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPublicAssistantText { get; init; }
    /// <summary>The actual selected catalogue model, for fresh downstream tool governance.</summary>
    public ProviderModelDescriptor? EffectiveModel { get; init; }
    /// <summary>The same canonical Task/Run after any acknowledged provider-attempt transition.</summary>
    public ProviderExecutionContext? ExecutionContext { get; init; }
}

/// <summary>
/// Defines the workspace tool service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IWorkspaceToolService
{
    string ResolveWorkspacePath(string workspaceRoot, string relativePath);
    Task<string> ReadTextAsync(string workspaceRoot, string relativePath, CancellationToken cancellationToken);
    Task WriteTextAtomicAsync(string workspaceRoot, string relativePath, string content, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> SearchFilesAsync(string workspaceRoot, string searchPattern, CancellationToken cancellationToken);
    Task<ProcessResult> RunProcessAsync(ProcessRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Represents bounded selection and focused-control context captured from the foreground desktop.
/// </summary>
public sealed record ComputerSelectionSnapshot(
    string? SelectedText, string? SourceApplication, string? SourceWindow,
    double? X, double? Y, double? Width, double? Height,
    string? AccessibleName, string? AutomationId, string? ControlType,
    bool? IsEnabled, bool? IsSelected, DateTimeOffset CapturedAt, bool WasTruncated);

/// <summary>
/// Defines the computer tool service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IComputerToolService
{
    /// <summary>Trusted installed backend capability; request payloads cannot override this platform boundary.</summary>
    bool IsSupported => OperatingSystem.IsWindows();
    /// <summary>Resolve a canonical installed app to the actual process/window or launch target. Unknown targets fail closed.</summary>
    ValueTask<bool> VerifyTargetAsync(string canonicalAppId, string toolName, System.Text.Json.JsonElement arguments,
        CancellationToken cancellationToken) => ValueTask.FromResult(false);
    Task<ComputerSelectionSnapshot?> GetSelectionSnapshotAsync(CancellationToken cancellationToken) =>
        Task.FromResult<ComputerSelectionSnapshot?>(null);
    Task<string> SnapshotAsync(CancellationToken cancellationToken);
    Task<string> ListWindowsAsync(CancellationToken cancellationToken);
    Task<string> LaunchAppAsync(string name, CancellationToken cancellationToken);
    Task<string> FocusWindowAsync(string title, CancellationToken cancellationToken);
    Task<string> InvokeAsync(string windowTitle, string name, string automationId, CancellationToken cancellationToken);
    Task<string> ClickAsync(string windowTitle, int x, int y, string button, CancellationToken cancellationToken);
    Task<string> TypeAsync(string windowTitle, string text, CancellationToken cancellationToken);
    Task<string> PressAsync(string windowTitle, string keys, CancellationToken cancellationToken);
    Task<string> CloseWindowAsync(string title, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the browser tool service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IBrowserToolService
{
    bool IsInteractiveAvailable => false;
    Task<string> NavigateAsync(string address, CancellationToken cancellationToken);
    Task<string> BackAsync(CancellationToken cancellationToken);
    Task<string> ForwardAsync(CancellationToken cancellationToken);
    Task<string> ReloadAsync(bool clearSiteCache, CancellationToken cancellationToken);
    Task<string> ReadVisibleTextAsync(CancellationToken cancellationToken);
    Task<string> ClickAsync(string selector, CancellationToken cancellationToken);
    Task<string> ClickTextAsync(string text, CancellationToken cancellationToken);
    Task<string> FillAsync(string selector, string value, CancellationToken cancellationToken);
    Task<string> ScrollAsync(double x, double y, CancellationToken cancellationToken);
}

/// <summary>
/// Represents process request and keeps its related state and behavior together.
/// </summary>
public sealed record ProcessRequest(string FileName, string Arguments, string WorkingDirectory, TimeSpan Timeout, IReadOnlyDictionary<string, string>? Environment = null, bool DetachGui = false)
{
    // Exact host argument vector. Positional constructor/legacy Arguments remain unchanged.
    // Maintained process owners copy it and refuse simultaneous nonempty Arguments.
    public IReadOnlyList<string>? ArgumentList { get; init; }

    // Same-process observation only. It supplies no command, environment,
    // authority or effect callback and cannot be injected through JSON.
    [System.Text.Json.Serialization.JsonIgnore]
    public ToolOutputCapture? OutputCapture { get; internal init; }
}
/// <summary>
/// Represents process result and keeps its related state and behavior together.
/// </summary>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, TimeSpan Duration, bool TimedOut);

/// <summary>
/// Defines the legacy state migrator contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface ILegacyStateMigrator
{
    Task<LegacyMigrationResult> MigrateIfNeededAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Represents legacy migration result and keeps its related state and behavior together.
/// </summary>
public sealed record LegacyMigrationResult(bool Attempted, bool Imported, int ConversationCount, int MessageCount, string? Note);

/// <summary>
/// Defines the mode registry contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IModeRegistry
{
    Task<IReadOnlyList<ModeDefinition>> GetModesAsync(CancellationToken cancellationToken);
    Task<ModeDefinition?> GetModeByKeyAsync(string key, CancellationToken cancellationToken);
    Task<ModeDefinition?> GetModeByIdAsync(Guid id, CancellationToken cancellationToken);
    Task UpsertModeAsync(ModeDefinition mode, CancellationToken cancellationToken);
    Task DeleteModeByKeyAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<IReadOnlyList<ModeVersion>> GetVersionsAsync(Guid modeId, CancellationToken cancellationToken);
    Task AddVersionAsync(ModeVersion version, CancellationToken cancellationToken);
    Task<IReadOnlyList<ModePermissionGrant>> GetGrantsAsync(Guid modeId, CancellationToken cancellationToken);
    Task UpsertGrantAsync(ModePermissionGrant grant, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the mode usage repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IModeUsageRepository
{
    Task RecordUsageAsync(Guid modeId, DateOnly date, CancellationToken cancellationToken);
    Task<IReadOnlyList<ModeUsage>> GetRecentUsageAsync(int days, CancellationToken cancellationToken);
    Task<int> GetTotalUseCountAsync(Guid modeId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ModeUsage>> GetUsageByModeAsync(Guid modeId, int limit, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the pin repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IPinRepository
{
    Task<IReadOnlyList<ModePin>> GetPinsAsync(CancellationToken cancellationToken);
    Task UpsertPinAsync(ModePin pin, CancellationToken cancellationToken);
    Task DeletePinAsync(Guid modeId, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the surface router contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface ISurfaceRouter
{
    Task<SurfaceKind> ResolveSurfaceAsync(string intent, HavenMode currentMode, CancellationToken cancellationToken);
    Task<IReadOnlyList<SurfaceRun>> GetRecentRunsAsync(int limit, CancellationToken cancellationToken);
    Task RecordRunAsync(SurfaceRun run, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the mode intent router contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IModeIntentRouter
{
    Task<IntentClassification> ClassifyAsync(string prompt, HavenMode currentMode, string? workspaceRoot, CancellationToken cancellationToken);
    Task<ModeSlot?> ResolveModeAsync(string prompt, HavenMode currentMode, string? workspaceRoot, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the activity log repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IActivityLogRepository
{
    Task<IReadOnlyList<ActivityEvent>> GetRecentAsync(int limit, CancellationToken cancellationToken);
    Task AddEventAsync(ActivityEvent activityEvent, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the conversation move repository contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IConversationMoveRepository
{
    Task RecordMoveAsync(ConversationMove move, CancellationToken cancellationToken);
    Task<IReadOnlyList<ConversationMove>> GetMovesAsync(Guid conversationId, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the companion dock service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface ICompanionDockService
{
    Task<bool> IsDockedAsync(Guid conversationId, CancellationToken cancellationToken);
    Task DockAsync(Guid conversationId, SurfaceKind surface, CancellationToken cancellationToken);
    Task UndockAsync(Guid conversationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> GetDockedConversationsAsync(SurfaceKind surface, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the browser tab host manager contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IBrowserTabHostManager
{
    Task<int> GetActiveTabCountAsync(CancellationToken cancellationToken);
    Task<bool> CanCompleteAsync(CancellationToken cancellationToken);
    Task<string> GetCompletionSummaryAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Defines the platform shell service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IPlatformShellService
{
    Task OpenExternalAsync(string url, CancellationToken cancellationToken);
    Task<string> GetClipboardTextAsync(CancellationToken cancellationToken);
    Task SetClipboardTextAsync(string text, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the app diagnostics contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IAppDiagnostics
{
    Task<IReadOnlyDictionary<string, string>> GetDiagnosticsAsync(CancellationToken cancellationToken);
    Task RecordErrorAsync(string component, string error, string? detail, CancellationToken cancellationToken);
    Task<IReadOnlyList<(string Component, string Error, DateTimeOffset Timestamp)>> GetRecentErrorsAsync(int limit, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the app command registry contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IAppCommandRegistry
{
    void Register(string key, string label, string description, Action execute);
    IReadOnlyList<(string Key, string Label, string Description)> GetAll();
}

/// <summary>
/// Defines the app database contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IAppDatabase
{
    Task InitializeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Defines the app paths contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IAppPaths
{
    string DataDirectory { get; }
    string DatabasePath { get; }
    string BrowserProfileDirectory { get; }
    string AttachmentsDirectory { get; }
    string LogsDirectory { get; }
    string LegacyStatePath { get; }
}
