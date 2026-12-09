using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Core;

namespace Haven.Application;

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
/// activities are persisted in the attributed reply's metadata as <c>toolActivities</c>.</summary>
public sealed partial class ChatSessionService
{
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

        var toolContextRequested = workspaceRoot is not null
            || capabilities is { Count: > 0 }
            || conversationToolGrant is { Count: > 0 };
        var selectedCapabilities = capabilities ?? [];
        using var computerPass = toolContextRequested ? computerTools.CreatePass() : null;
        IReadOnlyList<PluginToolBinding> pluginBindings = [];
        ToolAvailabilityPlan? toolPlan = null;
        if (toolContextRequested)
        {
            var mcpDefinitions = mcpTools is null ? []
                : await mcpTools.GetDefinitionsAsync(selectedCapabilities, cancellationToken).ConfigureAwait(false);
            var calendarDefinitions = calendarTools is null ? []
                : await calendarTools.GetDefinitionsAsync(selectedCapabilities, cancellationToken).ConfigureAwait(false);
            pluginBindings = pluginTools?.GetBindings(selectedCapabilities) ?? [];
            toolPlan = CreateAvailabilityPlan(
                conversation.Mode, workspaceRoot, selectedCapabilities,
                filePermission, commandPermission, browserPermission,
                computerPass?.Definitions ?? [], mcpDefinitions, calendarDefinitions, pluginBindings)
                .RestrictToModel(model);
        }

        var sendGate = new SemaphoreSlim(1, 1);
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
                        var participant = collaboration.Participants.Single(
                            item => item.ParticipantId == request.ParticipantId);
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
                        var offered = toolPlan is null ? []
                            : toolPlan.Definitions
                                .Where(definition => request.EffectiveToolPermissions.Contains(definition.Name))
                                .ToArray();
                        string? text;
                        if (offered.Length == 0)
                        {
                            var ollamaRequest = new OllamaChatRequest(model.Name, messages, effort,
                                system.ToString(), EnableTools: false, Options: generationOptions);
                            var reply = new StringBuilder();
                            await foreach (var chunk in ollama.StreamChatAsync(ollamaRequest, token).ConfigureAwait(false))
                                reply.Append(chunk);
                            text = reply.ToString().Trim();
                        }
                        else
                        {
                            text = await RunCollaborativeToolLoopAsync(
                                request, messages, offered, system.ToString(), activities, token).ConfigureAwait(false);
                        }
                        lock (activitiesGate)
                            activitiesByParticipant[request.ParticipantId] = activities.ToArray();
                        return text is { Length: > 0 } ? new CollaborativeReply(text) : null;
                    }
                    finally { sendGate.Release(); }

                    async Task<string?> RunCollaborativeToolLoopAsync(
                        CollaborativeRunRequest runRequest,
                        IReadOnlyList<OllamaMessage> contextMessages,
                        IReadOnlyList<OllamaToolDefinition> offeredTools,
                        string systemPrompt,
                        List<ToolActivity> collected,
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
                                new OllamaToolRequest(model.Name, turns, offeredTools, effort, systemPrompt, generationOptions),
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
                                var result = await ExecuteCollaborativeToolAsync(
                                    call, runRequest, offeredTools, participantOperationId, turnToken).ConfigureAwait(false);
                                collected.Add(result.Activity);
                                turns.Add(new OllamaToolTurn("tool", result.Output, ToolName: call.Name));
                            }
                        }
                        if (string.IsNullOrWhiteSpace(finalText))
                        {
                            var lastContent = turns.LastOrDefault(turn => turn.Role == "assistant" && !string.IsNullOrWhiteSpace(turn.Content))?.Content;
                            finalText = !string.IsNullOrWhiteSpace(lastContent) ? lastContent
                                : $"Stopped after reaching the tool-call safety limit of {toolCallLimit}. Review the activity before continuing.";
                        }
                        return finalText.Trim();
                    }

                    async Task<WorkspaceToolResult> ExecuteCollaborativeToolAsync(
                        OllamaToolCall call,
                        CollaborativeRunRequest runRequest,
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
                        if (toolPlan is null || !toolPlan.TryGetRuntime(call.Name, out var runtime))
                            return Fail(toolPlan?.GetUnavailableReason(call.Name) ?? "Tool unavailable.");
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
                                ToolRuntimeKind.Workspace when workspaceRoot is not null => await ExecuteWorkspaceAsync(),
                                ToolRuntimeKind.Computer when computerPass is not null => await computerPass.ExecuteAsync(call, execToken).ConfigureAwait(false),
                                ToolRuntimeKind.Browser when browserTools is not null => await browserTools.ExecuteAsync(call, execToken).ConfigureAwait(false),
                                ToolRuntimeKind.Automation when automationTools is not null => await automationTools.ExecuteAsync(call, conversation.Mode, conversation.Id, conversation.ContainerId, execToken).ConfigureAwait(false),
                                ToolRuntimeKind.Mcp when mcpTools is not null => await mcpTools.ExecuteAsync(call, selectedCapabilities, Approvable(commandPermission), execToken).ConfigureAwait(false),
                                ToolRuntimeKind.Calendar when calendarTools is not null => await calendarTools.ExecuteAsync(call, selectedCapabilities, Approvable(commandPermission), execToken).ConfigureAwait(false),
                                ToolRuntimeKind.Plugin when pluginTools is not null => await ExecutePluginAsync(),
                                _ => Fail(toolPlan?.GetUnavailableReason(call.Name) ?? "Tool unavailable."),
                            };
                        }
                        finally { approval?.Dispose(); }

                        async Task<WorkspaceToolResult> ExecuteWorkspaceAsync()
                        {
                            if (checkpoints is not null &&
                                ModelToolPermissionMap.Map(call.Name) == RestrictedModelCapability.EditFiles)
                                await checkpoints.EnsureBeforeMutationAsync(
                                    participantOperationId, conversation.Id, conversation.ContainerId,
                                    workspaceRoot!, checkpoints.Mode, execToken).ConfigureAwait(false);
                            return await workspaceTools.ExecuteAsync(
                                workspaceRoot!, call, execToken, conversation.Id, conversation.ContainerId).ConfigureAwait(false);
                        }

                        async Task<WorkspaceToolResult> ExecutePluginAsync()
                        {
                            var binding = pluginBindings.FirstOrDefault(
                                item => item.Definition.Name.Equals(call.Name, StringComparison.Ordinal));
                            if (binding is null)
                                return Fail("Plugin binding was not found for this pass.");
                            return await pluginTools!.ExecuteAsync(
                                binding, call, participantOperationId, invocationId, Approvable(commandPermission), execToken).ConfigureAwait(false);
                        }
                    }
                },
                conversationToolGrant,
                directedParticipantIds,
                directedToAllAgents,
                cancellationToken: cancellationToken,
                onMessageCommitted: async (message, token) =>
                {
                    var author = collaboration.Participants.FirstOrDefault(
                        item => item.ParticipantId == message.AuthorParticipantId);
                    var isUser = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId;
                    IReadOnlyList<ToolActivity>? activities = null;
                    lock (activitiesGate)
                    {
                        if (activitiesByParticipant.TryGetValue(message.AuthorParticipantId, out var found))
                        {
                            activities = found;
                            activitiesByParticipant.Remove(message.AuthorParticipantId);
                        }
                    }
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
                        isUser ? null : model.Name, metadata, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        finally { sendGate.Dispose(); }
    }
}
