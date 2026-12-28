using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Core;

namespace Haven.Application;

/// <summary>Result of one supervised assignment execution: the terminal assignment state, the
/// coordinator reply message that evidenced completion (null when declined), and every tool
/// activity the execution produced.</summary>
public sealed record CollaborativeAssignmentOutcome(
    string TaskId,
    string ParticipantId,
    CollaborativeAssignmentState State,
    string? ReplyMessageId,
    IReadOnlyList<ToolActivity> Activities,
    string? Reason = null);

/// <summary>Terminal outcome of one procedure-graph step, in execution order.</summary>
public sealed record CollaborativeProcedureStepOutcome(
    string StepId,
    string TaskId,
    string ParticipantId,
    CollaborativeAssignmentState State,
    string? ReplyMessageId,
    IReadOnlyList<ToolActivity> Activities,
    string? Reason = null);

/// <summary>Terminal outcome of a sequenced procedure: every step completed, or the first
/// step that did not complete (<see cref="StoppedAtStepId"/>) with downstream steps blocked.</summary>
public sealed record CollaborativeProcedureOutcome(
    bool Completed,
    IReadOnlyList<CollaborativeProcedureStepOutcome> Steps,
    string? StoppedAtStepId = null,
    string? Reason = null);

/// <summary>Canonical Chat/Spaces integration for <see cref="CollaborativeConversation"/>
/// (Multi-Agent Chat and persistent Assistant Teams). The coordinator owns routing, scope and
/// visibility; this service owns execution through the SAME ollama client and conversation
/// repository as ordinary chat, persisting every committed message in turn order with its
/// immutable participant attribution. Each participant's model request is built only from its
/// eligible shared context plus its own private notes — directed messages for other
/// participants and other participants' private notes never enter it. Participant sends are
/// serialised through one gate because this service instance carries single-execution state,
/// even though the coordinator dispatches recipients in parallel.
///
/// Tool execution: when the caller supplies tool context (a workspace root and/or selected
/// capabilities and/or a non-empty conversation grant), the offered definitions come from the
/// canonical availability plan for this conversation/mode/permissions restricted to the model,
/// intersected per participant with <see cref="CollaborativeRunRequest.EffectiveToolPermissions"/>
/// (participant permissions ∩ conversation grant). Calls execute through the same canonical
/// runtimes as ordinary chat (workspace/computer/browser/automation/MCP/calendar/plugin),
/// behind the conversation safety gate, conversation approval policy where composed, and the
/// workspace checkpoint before file mutations; the per-participant call count is bounded by
/// the generation action limit. A participant offered no tools keeps the plain text turn.
/// Collaborative tools run as ordinary conversation tools: they are not admitted under a
/// canonical agentic task (no task custody is fabricated for a turn), and a model-emitted
/// call outside the participant's offered set is refused before dispatch. Executed tool
/// activities are persisted in the attributed reply's metadata as <c>toolActivities</c>.
///
/// Procedure supervision (s4.C.a.ii.6.e/f): <see cref="ExecuteAssignmentAsync"/> executes one
/// coordinator assignment through the same participant executor — begin (Running) → execute
/// (text/tool loop above) → assignee reply appended and persisted → complete only with that
/// reply id as evidence, or decline recorded when the participant produces no reply. One call
/// is one bounded attempt; re-executing a completed assignment is refused, and a Running
/// assignment may be retried explicitly after a failed attempt.
/// <see cref="ExecuteProcedureAsync"/> sequences a whole <see cref="CollaborativeProcedureGraph"/>
/// in dependency order over those single-assignment executions, blocking downstream steps
/// when a step does not complete.</summary>
public sealed partial class ChatSessionService
{
    /// <summary>Maximum number of collaborative team participants executed concurrently in a single turn
    /// (matches dual-GPU 16+16 local swarm capacity).</summary>
    public const int DefaultMaxConcurrentCollaborativeParticipants = 32;
    private sealed class CollaborativeToolContext : IDisposable
    {
        public required ToolAvailabilityPlan? Plan { get; init; }
        public required ComputerToolPass? ComputerPass { get; init; }
        public required IReadOnlyList<PluginToolBinding> PluginBindings { get; init; }
        public required IReadOnlyCollection<ActiveCapability> Capabilities { get; init; }
        public required string? WorkspaceRoot { get; init; }
        public required PermissionMode CommandPermission { get; init; }

        public void Dispose() => ComputerPass?.Dispose();
    }

    private async Task<CollaborativeToolContext> BuildCollaborativeToolContextAsync(
        Conversation conversation, ModelDescriptor model, IReadOnlySet<string>? conversationToolGrant,
        string? workspaceRoot, IReadOnlyCollection<ActiveCapability>? capabilities,
        PermissionMode filePermission, PermissionMode commandPermission, PermissionMode browserPermission,
        CancellationToken token)
    {
        var requested = workspaceRoot is not null
            || capabilities is { Count: > 0 }
            || conversationToolGrant is { Count: > 0 };
        var selected = capabilities ?? [];
        if (!requested)
        {
            return new CollaborativeToolContext
            {
                Plan = null, ComputerPass = null, PluginBindings = [],
                Capabilities = selected, WorkspaceRoot = workspaceRoot,
                CommandPermission = commandPermission,
            };
        }
        var computerPass = computerTools.CreatePass();
        try
        {
            var mcpDefinitions = mcpTools is null ? []
                : await mcpTools.GetDefinitionsAsync(selected, token).ConfigureAwait(false);
            var calendarDefinitions = calendarTools is null ? []
                : await calendarTools.GetDefinitionsAsync(selected, token).ConfigureAwait(false);
            var pluginBindings = pluginTools?.GetBindings(selected) ?? [];
            var plan = CreateAvailabilityPlan(
                conversation.Mode, workspaceRoot, selected,
                filePermission, commandPermission, browserPermission,
                computerPass.Definitions, mcpDefinitions, calendarDefinitions, pluginBindings)
                .RestrictToModel(model);
            return new CollaborativeToolContext
            {
                Plan = plan, ComputerPass = computerPass, PluginBindings = pluginBindings,
                Capabilities = selected, WorkspaceRoot = workspaceRoot,
                CommandPermission = commandPermission,
            };
        }
        catch
        {
            computerPass.Dispose();
            throw;
        }
    }

    private async Task PersistCollaborativeMessageAsync(
        Conversation conversation, CollaborativeConversation collaboration,
        CollaborativeMessage message, ModelDescriptor model,
        IReadOnlyList<ToolActivity>? activities, CancellationToken token)
    {
        var author = collaboration.Participants.FirstOrDefault(
            item => item.ParticipantId == message.AuthorParticipantId);
        var isUser = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId;
        var metadataObject = new JsonObject
        {
            ["collaborativeConversationId"] = message.ConversationId,
            ["authorParticipantId"] = message.AuthorParticipantId,
            ["kind"] = message.Kind.ToString(),
            ["directedParticipantIds"] = JsonSerializer.SerializeToNode(message.DirectedParticipantIds, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            ["directedToAllAgents"] = message.DirectedToAllAgents,
            ["relevant"] = message.Relevant,
            ["sequence"] = message.Sequence,
            ["taskId"] = message.TaskId,
        };
        if (activities is { Count: > 0 })
            metadataObject["toolActivities"] = JsonSerializer.SerializeToNode(activities);
        var metadata = metadataObject.ToJsonString();
        await conversations.AddMessageAsync(new ChatMessage(
            Guid.NewGuid(), conversation.Id,
            isUser ? MessageRole.User : MessageRole.Assistant,
            message.Content, isUser ? null : author?.DisplayName ?? message.AuthorParticipantId,
            isUser ? null : (string.IsNullOrWhiteSpace(author?.ModelId) ? model.Name : author.ModelId), metadata, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
    }

    /// <summary>Runs one participant (text or tool loop). Caller owns serialisation: this
    /// service instance carries single-execution state, so concurrent participant runs must
    /// be gated by the caller (the turn gate in <see cref="SendCollaborativeAsync"/>).
    /// Relevance gating happens first: when the trigger message is in the participant's
    /// eligible context and <see cref="CollaborativeRelevanceClassifier"/> classifies it
    /// irrelevant for this participant, the run declines without any model call.</summary>
    private async Task<(string? Text, bool Relevant)> RunCollaborativeParticipantAsync(
        Conversation conversation, CollaborativeConversation collaboration,
        ModelDescriptor model, EffortLevel effort, GenerationOptions? generationOptions,
        CollaborativeToolContext toolContext, CollaborativeRunRequest request,
        List<ToolActivity> activities, CancellationToken token)
    {
        var participant = collaboration.Participants.Single(
            item => item.ParticipantId == request.ParticipantId);
        var trigger = request.EligibleContext.LastOrDefault(m => m.MessageId == request.TriggerMessageId);
        var relevance = trigger is null
            ? new CollaborativeRelevanceAssessment(true, "trigger-not-in-context", 1)
            : CollaborativeRelevanceClassifier.Classify(
                participant, trigger, collaboration.AssignmentsFor(participant.ParticipantId));
        if (!relevance.Relevant) return (null, false);
        var system = new StringBuilder(participant.Instructions);
        if (request.PrivateNotes.Count > 0)
            system.Append("\nYour private notes (only you can see these):\n")
                  .AppendJoin("\n", request.PrivateNotes);
        var messages = request.EligibleContext.Select(message =>
        {
            var authorName = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId
                ? "User"
                : collaboration.Participants.FirstOrDefault(item => item.ParticipantId == message.AuthorParticipantId)?.DisplayName ?? message.AuthorParticipantId;
            var content = message.AuthorParticipantId == request.ParticipantId
                ? message.Content
                : $"{authorName}: {message.Content}";
            return new OllamaMessage(message.AuthorParticipantId == CollaborativeConversation.UserAuthorId ? "user" : "assistant", content);
        }).ToArray();
        var effectiveModelName = string.IsNullOrWhiteSpace(participant.ModelId) ? model.Name : participant.ModelId;
        var offered = toolContext.Plan is null ? []
            : toolContext.Plan.Definitions
                .Where(definition => request.EffectiveToolPermissions.Contains(definition.Name))
                .ToArray();
        if (offered.Length == 0)
        {
            var ollamaRequest = new OllamaChatRequest(effectiveModelName, messages, effort,
                system.ToString(), EnableTools: false, Options: generationOptions);
            var reply = new StringBuilder();
            await foreach (var chunk in ollama.StreamChatAsync(ollamaRequest, token).ConfigureAwait(false))
                reply.Append(chunk);
            var text = reply.ToString().Trim();
            return (text.Length == 0 ? null : text, relevance.Relevant);
        }
        var toolText = await RunToolLoopAsync(messages, offered, system.ToString(), token).ConfigureAwait(false);
        return (toolText, relevance.Relevant);

        async Task<string?> RunToolLoopAsync(
            IReadOnlyList<OllamaMessage> contextMessages,
            IReadOnlyList<OllamaToolDefinition> offeredTools,
            string systemPrompt,
            CancellationToken turnToken)
        {
            var turns = contextMessages
                .Select(message => new OllamaToolTurn(message.Role, message.Content))
                .ToList();
            var toolCallLimit = Math.Clamp(generationOptions?.ActionLimit ?? 24, 1, 100);
            var participantOperationId = Guid.NewGuid();
            var callsUsed = 0;
            string? finalText = null;
            while (callsUsed < toolCallLimit)
            {
                turnToken.ThrowIfCancellationRequested();
                var response = await ollama.ChatWithToolsAsync(
                    new OllamaToolRequest(effectiveModelName, turns, offeredTools, effort, systemPrompt, generationOptions),
                    turnToken).ConfigureAwait(false);
                turns.Add(new OllamaToolTurn("assistant", response.Content ?? "", response.ToolCalls));
                if (response.ToolCalls.Count == 0)
                {
                    finalText = response.Content;
                    break;
                }
                foreach (var call in response.ToolCalls)
                {
                    if (callsUsed >= toolCallLimit) break;
                    callsUsed++;
                    var result = await ExecuteToolAsync(call, offeredTools, participantOperationId, turnToken).ConfigureAwait(false);
                    activities.Add(result.Activity);
                    turns.Add(new OllamaToolTurn("tool", result.Output, ToolName: call.Name));
                }
            }
            if (string.IsNullOrWhiteSpace(finalText))
            {
                var lastContent = turns.LastOrDefault(turn => turn.Role == "assistant" && !string.IsNullOrWhiteSpace(turn.Content))?.Content;
                finalText = !string.IsNullOrWhiteSpace(lastContent) ? lastContent
                    : $"Stopped after reaching the tool-call safety limit of {toolCallLimit}. Review the activity before continuing.";
            }
            var trimmed = finalText.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        async Task<WorkspaceToolResult> ExecuteToolAsync(
            OllamaToolCall call,
            IReadOnlyList<OllamaToolDefinition> offeredTools,
            Guid participantOperationId,
            CancellationToken turnToken)
        {
            WorkspaceToolResult Fail(string detail) => new(
                new ToolActivity(Guid.NewGuid(), call.Name.Replace('_', ' '), detail, false, TimeSpan.Zero, DateTimeOffset.UtcNow),
                "Tool error: " + detail);
            // Defence in depth: a model-emitted call outside this participant's
            // offered intersection is refused before any runtime dispatch.
            if (!offeredTools.Any(definition => definition.Name == call.Name))
                return Fail("This participant was not offered that tool in this turn.");
            if (toolContext.Plan is null || !toolContext.Plan.TryGetRuntime(call.Name, out var runtime))
                return Fail(toolContext.Plan?.GetUnavailableReason(call.Name) ?? "Tool unavailable.");
            await safety.EnsureMayActAsync(conversation.Id, $"chat.collaborative-tool.{call.Name}", turnToken).ConfigureAwait(false);
            var invocationId = Guid.NewGuid();
            ConversationToolApproval? approval = null;
            var execToken = turnToken;
            try
            {
                if (_conversationApprovalPolicies is { } policies &&
                    conversation.Mode == HavenMode.Chat && conversation.Kind == ConversationKind.Chat)
                {
                    approval = await policies.AcquireAsync(conversation, call, runtime,
                        participantOperationId, invocationId, DescribeTool(call), turnToken).ConfigureAwait(false);
                    if (!approval.Allowed)
                    {
                        var detail = approval.Refusal ?? "Conversation approval was withheld.";
                        return new WorkspaceToolResult(
                            new ToolActivity(Guid.NewGuid(), call.Name.Replace('_', ' '), detail, false, TimeSpan.Zero, DateTimeOffset.UtcNow),
                            "Tool not dispatched: " + detail);
                    }
                    await policies.ValidateAsync(conversation, call, approval, turnToken).ConfigureAwait(false);
                    execToken = approval.Token;
                }
                return runtime switch
                {
                    ToolRuntimeKind.Workspace when toolContext.WorkspaceRoot is not null => await ExecuteWorkspaceAsync(),
                    ToolRuntimeKind.Computer when toolContext.ComputerPass is not null => await toolContext.ComputerPass.ExecuteAsync(call, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Browser when browserTools is not null => await browserTools.ExecuteAsync(call, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Automation when automationTools is not null => await automationTools.ExecuteAsync(call, conversation.Mode, conversation.Id, conversation.ContainerId, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Mcp when mcpTools is not null => await mcpTools.ExecuteAsync(call, toolContext.Capabilities, Approvable(toolContext.CommandPermission), execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Calendar when calendarTools is not null => await calendarTools.ExecuteAsync(call, toolContext.Capabilities, Approvable(toolContext.CommandPermission), execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Boards when _boardsTools is not null => await _boardsTools.ExecuteAsync(call, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Plugin when pluginTools is not null => await ExecutePluginAsync(),
                    _ => Fail(toolContext.Plan?.GetUnavailableReason(call.Name) ?? "Tool unavailable."),
                };
            }
            finally { approval?.Dispose(); }

            async Task<WorkspaceToolResult> ExecuteWorkspaceAsync()
            {
                if (checkpoints is not null &&
                    ModelToolPermissionMap.Map(call.Name) == RestrictedModelCapability.EditFiles)
                    await checkpoints.EnsureBeforeMutationAsync(
                        participantOperationId, conversation.Id, conversation.ContainerId,
                        toolContext.WorkspaceRoot!, checkpoints.Mode, execToken).ConfigureAwait(false);
                return await workspaceTools.ExecuteAsync(
                    toolContext.WorkspaceRoot!, call, execToken, conversation.Id, conversation.ContainerId).ConfigureAwait(false);
            }

            async Task<WorkspaceToolResult> ExecutePluginAsync()
            {
                var binding = toolContext.PluginBindings.FirstOrDefault(
                    item => item.Definition.Name.Equals(call.Name, StringComparison.Ordinal));
                if (binding is null)
                    return Fail("Plugin binding was not found for this pass.");
                return await pluginTools!.ExecuteAsync(
                    binding, call, participantOperationId, invocationId, Approvable(toolContext.CommandPermission), execToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Runs one collaborative user turn in a canonical conversation and persists every
    /// committed message (user message first, then each attributed reply) through the same
    /// repository ordinary chat uses.</summary>
    public async Task<CollaborativeTurnOutcome> SendCollaborativeAsync(
        Conversation conversation,
        CollaborativeConversation collaboration,
        string prompt,
        ModelDescriptor model,
        EffortLevel effort,
        IReadOnlySet<string>? conversationToolGrant = null,
        IEnumerable<string>? directedParticipantIds = null,
        bool directedToAllAgents = true,
        GenerationOptions? generationOptions = null,
        string? workspaceRoot = null,
        IReadOnlyCollection<ActiveCapability>? capabilities = null,
        PermissionMode filePermission = PermissionMode.FullAccess,
        PermissionMode commandPermission = PermissionMode.FullAccess,
        PermissionMode browserPermission = PermissionMode.FullAccess,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(model);
        if (!string.Equals(collaboration.ConversationId, conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Collaborative conversation '{collaboration.ConversationId}' does not name canonical conversation '{conversation.Id:D}'; refusing to persist a turn across conversations.");
        await safety.EnsureMayActAsync(conversation.Id, "chat.collaborative-send", cancellationToken).ConfigureAwait(false);
        using var toolContext = await BuildCollaborativeToolContextAsync(
            conversation, model, conversationToolGrant, workspaceRoot, capabilities,
            filePermission, commandPermission, browserPermission, cancellationToken).ConfigureAwait(false);
        var sendGate = new SemaphoreSlim(DefaultMaxConcurrentCollaborativeParticipants, DefaultMaxConcurrentCollaborativeParticipants);
        var activitiesByParticipant = new Dictionary<string, IReadOnlyList<ToolActivity>>(StringComparer.Ordinal);
        var activitiesGate = new object();
        try
        {
            return await collaboration.RunTurnAsync(
                prompt,
                async (request, token) =>
                {
                    await sendGate.WaitAsync(token).ConfigureAwait(false);
                    var activities = new List<ToolActivity>();
                    try
                    {
                        var (text, relevant) = await RunCollaborativeParticipantAsync(
                            conversation, collaboration, model, effort, generationOptions,
                            toolContext, request, activities, token).ConfigureAwait(false);
                        lock (activitiesGate)
                            activitiesByParticipant[request.ParticipantId] = activities.ToArray();
                        return text is { Length: > 0 } ? new CollaborativeReply(text, Relevant: relevant) : null;
                    }
                    finally { sendGate.Release(); }
                },
                conversationToolGrant,
                directedParticipantIds,
                directedToAllAgents,
                cancellationToken: cancellationToken,
                onMessageCommitted: async (message, token) =>
                {
                    IReadOnlyList<ToolActivity>? activities = null;
                    lock (activitiesGate)
                    {
                        if (activitiesByParticipant.TryGetValue(message.AuthorParticipantId, out var found))
                        {
                            activities = found;
                            activitiesByParticipant.Remove(message.AuthorParticipantId);
                        }
                    }
                    await PersistCollaborativeMessageAsync(
                        conversation, collaboration, message, model, activities, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        finally { sendGate.Dispose(); }
    }

    /// <summary>Procedure supervisor for one collaborative assignment (s4.C.a.ii.6.e/f):
    /// begins the assignment in the coordinator, executes it through the same participant
    /// executor as ordinary collaborative turns (eligible context incl. the assignment
    /// message, private notes confined to the assignee, per-participant tool intersection,
    /// bounded tool loop), appends and persists the assignee's reply attributed to them,
    /// then completes the assignment only with that reply as evidence. An empty reply
    /// records a decline and persists no reply. One call is one attempt: a completed
    /// assignment refuses re-execution; a declined or still-running assignment may be
    /// retried by calling again.</summary>
    public async Task<CollaborativeAssignmentOutcome> ExecuteAssignmentAsync(
        Conversation conversation,
        CollaborativeConversation collaboration,
        string taskId,
        string participantId,
        ModelDescriptor model,
        EffortLevel effort,
        IReadOnlySet<string>? conversationToolGrant = null,
        GenerationOptions? generationOptions = null,
        string? workspaceRoot = null,
        IReadOnlyCollection<ActiveCapability>? capabilities = null,
        PermissionMode filePermission = PermissionMode.FullAccess,
        PermissionMode commandPermission = PermissionMode.FullAccess,
        PermissionMode browserPermission = PermissionMode.FullAccess,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(model);
        if (string.IsNullOrWhiteSpace(taskId)) throw new ArgumentException("Task identity is required.", nameof(taskId));
        if (string.IsNullOrWhiteSpace(participantId)) throw new ArgumentException("Participant identity is required.", nameof(participantId));
        if (!string.Equals(collaboration.ConversationId, conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Collaborative conversation '{collaboration.ConversationId}' does not name canonical conversation '{conversation.Id:D}'; refusing to execute an assignment across conversations.");
        await safety.EnsureMayActAsync(conversation.Id, "chat.collaborative-assignment", cancellationToken).ConfigureAwait(false);
        collaboration.BeginAssignmentExecution(taskId, participantId);
        var request = collaboration.AssignmentRequest(taskId, participantId, conversationToolGrant);
        using var toolContext = await BuildCollaborativeToolContextAsync(
            conversation, model, conversationToolGrant, workspaceRoot, capabilities,
            filePermission, commandPermission, browserPermission, cancellationToken).ConfigureAwait(false);
        var activities = new List<ToolActivity>();
        var (text, _) = await RunCollaborativeParticipantAsync(
            conversation, collaboration, model, effort, generationOptions,
            toolContext, request, activities, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
        {
            const string reason = "The assigned participant declined the task for this execution.";
            var declined = collaboration.DeclineAssignmentExecution(taskId, participantId, reason);
            return new CollaborativeAssignmentOutcome(
                taskId, participantId, declined.State, null, activities.ToArray(), reason);
        }
        var reply = collaboration.AppendAssignmentReply(participantId, text, request.TriggerMessageId, taskId);
        await PersistCollaborativeMessageAsync(
            conversation, collaboration, reply, model, activities, cancellationToken).ConfigureAwait(false);
        var completed = collaboration.CompleteAssignmentExecution(taskId, participantId, reply.MessageId);
        return new CollaborativeAssignmentOutcome(
            taskId, participantId, completed.State, reply.MessageId, activities.ToArray());
    }

    /// <summary>Sequences a procedure graph over collaborative assignments (s4.C.a.ii.6.e/f):
    /// validates the graph, preflights that every step's assignment exists on the roster
    /// (nothing executes on an invalid graph), then executes steps in dependency order —
    /// one bounded supervisor attempt per step via <see cref="ExecuteAssignmentAsync"/>, each
    /// completing only on its assignee's attributed reply evidence. The first step that does
    /// not complete stops the sequence: every not-yet-executed step is blocked in the
    /// coordinator with the stopping step as its reason. Caller supplies the same tool
    /// context a single assignment execution would use.</summary>
    public async Task<CollaborativeProcedureOutcome> ExecuteProcedureAsync(
        Conversation conversation,
        CollaborativeConversation collaboration,
        CollaborativeProcedureGraph graph,
        ModelDescriptor model,
        EffortLevel effort,
        IReadOnlySet<string>? conversationToolGrant = null,
        GenerationOptions? generationOptions = null,
        string? workspaceRoot = null,
        IReadOnlyCollection<ActiveCapability>? capabilities = null,
        PermissionMode filePermission = PermissionMode.FullAccess,
        PermissionMode commandPermission = PermissionMode.FullAccess,
        PermissionMode browserPermission = PermissionMode.FullAccess,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(model);
        if (!string.Equals(collaboration.ConversationId, conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Collaborative conversation '{collaboration.ConversationId}' does not name canonical conversation '{conversation.Id:D}'; refusing to execute a procedure across conversations.");
        var ordered = graph.TopologicalOrder();
        // Preflight under the coordinator lock via its own reads: every step must name a
        // roster participant with an existing assignment for the step's task.
        foreach (var step in ordered)
        {
            var assigned = collaboration.AssignmentsFor(step.ParticipantId)
                .Any(record => record.TaskId == step.TaskId);
            if (!assigned)
                throw new ArgumentException(
                    $"Procedure step '{step.StepId}' names task '{step.TaskId}' for participant '{step.ParticipantId}', who has no such assignment; refusing to start the graph.",
                    nameof(graph));
        }

        var outcomes = new List<CollaborativeProcedureStepOutcome>();
        var completedSteps = new HashSet<string>(StringComparer.Ordinal);
        string? stoppedAt = null;
        string? stopReason = null;
        foreach (var step in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stoppedAt is not null)
            {
                var reason = $"Blocked: procedure stopped at step '{stoppedAt}' ({stopReason}).";
                var current = collaboration.AssignmentsFor(step.ParticipantId)
                    .Single(record => record.TaskId == step.TaskId);
                var state = current.State == CollaborativeAssignmentState.Assigned
                    ? collaboration.BlockAssignmentExecution(step.TaskId, step.ParticipantId, reason).State
                    : current.State;
                outcomes.Add(new CollaborativeProcedureStepOutcome(
                    step.StepId, step.TaskId, step.ParticipantId, state, null, [], reason));
                continue;
            }
            var outcome = await ExecuteAssignmentAsync(
                conversation, collaboration, step.TaskId, step.ParticipantId, model, effort,
                conversationToolGrant, generationOptions, workspaceRoot, capabilities,
                filePermission, commandPermission, browserPermission, cancellationToken).ConfigureAwait(false);
            outcomes.Add(new CollaborativeProcedureStepOutcome(
                step.StepId, step.TaskId, step.ParticipantId, outcome.State,
                outcome.ReplyMessageId, outcome.Activities, outcome.Reason));
            if (outcome.State == CollaborativeAssignmentState.Completed)
            {
                completedSteps.Add(step.StepId);
            }
            else
            {
                stoppedAt = step.StepId;
                stopReason = outcome.Reason ?? $"Step '{step.StepId}' ended {outcome.State}.";
            }
        }
        return new CollaborativeProcedureOutcome(
            Completed: stoppedAt is null,
            Steps: outcomes,
            StoppedAtStepId: stoppedAt,
            Reason: stoppedAt is null ? null : $"Stopped at step '{stoppedAt}': {stopReason}");
    }
}
