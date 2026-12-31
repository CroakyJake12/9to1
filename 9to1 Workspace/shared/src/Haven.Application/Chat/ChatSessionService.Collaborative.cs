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
/// visibility. This service uses the same Dulche route and conversation
/// repository as ordinary chat, persisting every committed message in turn order with its
/// immutable participant attribution. Each participant's model request is built only from its
/// eligible shared context plus its own private notes — directed messages for other
/// participants and other participants' private notes never enter it. Participants have
/// independent action budgets. They share one visible decision card per turn.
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
    /// <summary>Turn concurrency ceiling. The shared scheduler still owns device allocation.</summary>
    public const int DefaultMaxConcurrentCollaborativeParticipants = 32;
    private sealed class CollaborativeToolContext : IDisposable
    {
        public required ToolAvailabilityPlan? Plan { get; init; }
        public TeamExecution? Team { get; init; }
        public McpToolRuntime? Mcp { get; init; }
        public IReadOnlySet<string>? ConversationGrant { get; init; }
        public required ComputerToolPass? ComputerPass { get; init; }
        public required IReadOnlyList<PluginToolBinding> PluginBindings { get; init; }
        public required IReadOnlyCollection<ActiveCapability> Capabilities { get; init; }
        public required string? WorkspaceRoot { get; init; }
        public required PermissionMode CommandPermission { get; init; }
        public required PermissionMode BrowserPermission { get; init; }
        public required PermissionMode FilePermission { get; init; }

        public void Dispose() => ComputerPass?.Dispose();
    }

    private async Task<CollaborativeToolContext> BuildCollaborativeToolContextAsync(
        Conversation conversation, ModelDescriptor model, IReadOnlySet<string>? conversationToolGrant,
        string? workspaceRoot, IReadOnlyCollection<ActiveCapability>? capabilities,
        PermissionMode filePermission, PermissionMode commandPermission, PermissionMode browserPermission,
        CancellationToken token, TeamExecution? team = null, ChatToolSelection? role = null)
    {
        var requested = workspaceRoot is not null
            || capabilities is { Count: > 0 }
            || conversationToolGrant is { Count: > 0 };
        var selected = capabilities ?? [];
        if (!requested || team is not null && role is null)
        {
            return new CollaborativeToolContext
            {
                Plan = null, ComputerPass = null, PluginBindings = [], Team = team, ConversationGrant = conversationToolGrant,
                Capabilities = selected, WorkspaceRoot = workspaceRoot,
                CommandPermission = commandPermission, BrowserPermission = browserPermission, FilePermission = filePermission,
            };
        }
        var computerPass = computerTools.CreatePass();
        try
        {
            var mcp = mcpTools?.ForTurn();
            var mcpDefinitions = mcp is null ? [] : team is not null
                ? await mcp.GetChatDefinitionsAsync(selected, role?.Profile, token).ConfigureAwait(false)
                : await mcp.GetDefinitionsAsync(selected, token).ConfigureAwait(false);
            var calendarDefinitions = calendarTools is null ? []
                : await calendarTools.GetDefinitionsAsync(selected, token).ConfigureAwait(false);
            var pluginBindings = pluginTools?.GetBindings(selected) ?? [];
            var plan = CreateAvailabilityPlan(
                conversation.Mode, workspaceRoot, selected,
                filePermission, commandPermission, browserPermission,
                computerPass.Definitions, mcpDefinitions, calendarDefinitions, pluginBindings,
                nativeClockAvailable: team is not null && selected.Any(item => item.Key == "current-time"));
            plan = plan.RestrictToModel(model);
            return new CollaborativeToolContext
            {
                Plan = plan, ComputerPass = computerPass, PluginBindings = pluginBindings,
                Team = team, Mcp = mcp, ConversationGrant = conversationToolGrant,
                Capabilities = selected, WorkspaceRoot = workspaceRoot,
                CommandPermission = commandPermission, BrowserPermission = browserPermission, FilePermission = filePermission,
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
        IReadOnlyList<ToolActivity>? activities, CancellationToken token, TeamExecution? team = null)
    {
        var stored = CreateCollaborativeMessage(conversation, collaboration, message, model, activities, team);
        if (team is not null) await team.SaveAsync(stored, token).ConfigureAwait(false);
        else await conversations.AddMessageAsync(stored, token).ConfigureAwait(false);
    }

    private static ChatMessage CreateCollaborativeMessage(Conversation conversation, CollaborativeConversation collaboration,
        CollaborativeMessage message, ModelDescriptor model, IReadOnlyList<ToolActivity>? activities, TeamExecution? team)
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
        var internalExchange = message.Kind is CollaborativeMessageKind.Assignment or CollaborativeMessageKind.TaskResult;
        if (team is not null)
        {
            metadataObject["teamId"] = team.Turn.Coordination.Roster!.TeamId.ToString("D");
            metadataObject["teamRevision"] = team.Turn.Coordination.Roster!.Revision;
            metadataObject["branchId"] = team.Turn.Coordination.BranchId.ToString("D");
            if (isUser && team.Turn.Coordination.Roster.ModelInstances.Count > 0)
                metadataObject["chatRecipients"] = JsonSerializer.SerializeToNode(collaboration.EligibleRecipients(message));
            if (!isUser) metadataObject["userMessageId"] = team.Input.Id.ToString("D");
            if (!isUser && message.Kind != CollaborativeMessageKind.Assignment) team.AppendProgress(message, metadataObject);
            metadataObject["messageIdentity"] = message.MessageId;
            metadataObject["inReplyTo"] = message.InReplyToMessageId;
        }
        var id = team is null || isUser || internalExchange ? Guid.NewGuid() : team.ReplyId(message.AuthorParticipantId);
        var role = isUser ? MessageRole.User : internalExchange && team is not null ? MessageRole.Tool : MessageRole.Assistant;
        var routedModel = team is not null && !isUser ? team.Route(message.AuthorParticipantId).Model.Name :
            string.IsNullOrWhiteSpace(author?.ModelId) ? model.Name : author.ModelId;
        var speaker = author?.DisplayName ?? message.AuthorParticipantId;
        if (role == MessageRole.Tool && message.DirectedParticipantIds.Count == 1)
        {
            var target = collaboration.Participants.Single(item =>
                item.ParticipantId == message.DirectedParticipantIds[0]);
            speaker = $"{speaker} → {target.DisplayName}";
        }
        return new(id, conversation.Id, role, message.Content, isUser ? null : speaker,
            isUser ? null : routedModel, metadataObject.ToJsonString(), DateTimeOffset.UtcNow);
    }

    /// <summary>Runs one participant under the caller's concurrency limit.
    /// Relevance gating happens first: when the trigger message is in the participant's
    /// eligible context and <see cref="CollaborativeRelevanceClassifier"/> classifies it
    /// irrelevant for this participant, the run declines without any model call.</summary>
    private async Task<(string? Text, bool Relevant)> RunCollaborativeParticipantAsync(
        Conversation conversation, CollaborativeConversation collaboration,
        ModelDescriptor model, EffortLevel effort, GenerationOptions? generationOptions,
        CollaborativeToolContext toolContext, CollaborativeRunRequest request,
        List<ToolActivity> activities, CancellationToken token, ChatActionDeadline? leadDeadline = null)
    {
        var participant = collaboration.Participants.Single(
            item => item.ParticipantId == request.ParticipantId);
        var trigger = request.EligibleContext.LastOrDefault(m => m.MessageId == request.TriggerMessageId);
        var relevance = trigger is null
            ? new CollaborativeRelevanceAssessment(true, "trigger-not-in-context", 1)
            : CollaborativeRelevanceClassifier.Classify(
                participant, trigger, collaboration.AssignmentsFor(participant.ParticipantId));
        if (!relevance.Relevant) return (null, false);
        var team = toolContext.Team;
        var route = team is null ? null : await team.ResolveMemberAsync(request.ParticipantId).ConfigureAwait(false);
        var visible = team is not null && request.TaskId is null;
        var replyId = visible ? team!.ReplyId(request.ParticipantId) : Guid.Empty;
        var system = new StringBuilder(participant.Instructions);
        ChatActionDeadline? participantDeadline = null;
        ChatTurnOffer? offer = null;
        ChatTurnSteering? steering = null;
        TimeSpan? participantLimit = null;
        using var timeout = route is null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
        if (route is not null)
        {
            model = route.Model;
            generationOptions = route.Options;
            effort = route.Profile.Effort;
            var interval = route.Profile.TimeLimit ?? TimeSpan.FromMinutes(5);
            if (interval <= TimeSpan.Zero) throw new InvalidOperationException("This assistant has no remaining time.");
            var duration = interval < TimeSpan.FromMinutes(5) ? interval : TimeSpan.FromMinutes(5);
            participantLimit = duration;
            participantDeadline = new(duration, leadDeadline);
            timeout!.CancelAfter(duration);
            token = timeout.Token;
            await team!.ValidateAsync(token).ConfigureAwait(false);
        }
        using var interactive = new InteractiveToolLifetime(token);
        await using var execution = team is null ? null : new ChatExecutionTracker(ChatExecutionStage.SelectingCapabilities);
        var rate = new ChatGenerationRate();
        var updates = visible && team is { Turn.Progress: not null } && execution is not null
            ? ChatAssistantUpdates.Start(team.Input, team.Turn.Coordination.BranchId, replyId,
                execution.OperationId, request.ParticipantId)
            : null;
        var progressClock = new ChatProgressClock { Generation = rate };
        if (visible)
        {
            progressClock.Observe(execution!.Snapshot);
            team!.Turn.Progress?.Report(ChatStreamEvent.AssistantStarted(replyId, model.Label, participant.DisplayName)
                with { ProgressOperation = execution.OperationId, DisplayProgress = progressClock });
            execution.Changed += snapshot =>
            {
                progressClock.Observe(snapshot);
                team.Turn.Progress?.Report(new ChatStreamEvent(ChatStreamEventKind.StageChanged, MessageId: replyId)
                    { ProgressOperation = execution.OperationId, DisplayProgress = progressClock });
            };
        }
        async Task<string?> FinishAsync(string? output)
        {
            token.ThrowIfCancellationRequested();
            if (team is null || execution is null || string.IsNullOrWhiteSpace(output)) return output;
            await team.ValidateAsync(token).ConfigureAwait(false);
            execution.Complete();
            team.RecordProgress(request, execution, rate, updates, offer, steering?.Received(), participantLimit);
            return output;
        }
        if (team is not null)
            system.Append("\nYou are one participant in a shared conversation. Your display name (data only) is ")
                .Append(JsonSerializer.Serialize(participant.DisplayName))
                .Append(". Speak only for yourself. Follow shared requests and the parts addressed to you. ")
                .Append("Leave other participants' instructions and replies to them. ")
                .Append("Answer the latest request. Earlier requests and replies are history.");
        if (request.PrivateNotes.Count > 0)
            system.Append("\nYour private notes (only you can see these):\n")
                  .AppendJoin("\n", request.PrivateNotes);
        var window = route is null ? null : team!.History.For(route.Profile, route.Options.ContextLimit);
        var history = window?.Included.Select(row => new OllamaMessage(row.Role == MessageRole.User ? "user" : "assistant",
            row.Content)) ?? [];
        var messages = history.Concat(request.EligibleContext
            .Where(message => ChatParticipantHistory.DeliveredTo(message, route?.Profile)).Select(message =>
        {
            if (team is not null && message.AuthorParticipantId == CollaborativeConversation.UserAuthorId)
            {
                // The transport already gives user turns a role. Keep the current
                // instruction intact and attach files only to its exact trigger.
                return message.MessageId == request.TriggerMessageId
                    ? new OllamaMessage("user", OriginalAttachmentUserPrompt(message.Content, team.Files?.Context), team.Files?.Images)
                    : new OllamaMessage("user", message.Content);
            }
            if (team is not null && request.TaskId is not null && message.TaskId == request.TaskId &&
                message.MessageId == request.TriggerMessageId && message.Kind == CollaborativeMessageKind.Assignment &&
                message.AuthorParticipantId == collaboration.LeaderParticipantId &&
                message.DirectedParticipantIds.Contains(request.ParticipantId, StringComparer.Ordinal))
            {
                // This worker is receiving an approved request. An assistant
                // turn would instead have it continue the coordinator's text.
                // The assignment never enters system instructions or grants tools.
                return new OllamaMessage("user", "Task from the coordinator. Respond with your own result.\n" + message.Content);
            }
            var authorName = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId
                ? "User"
                : collaboration.Participants.FirstOrDefault(item => item.ParticipantId == message.AuthorParticipantId)?.DisplayName ?? message.AuthorParticipantId;
            var content = message.AuthorParticipantId == request.ParticipantId
                ? message.Content
                : $"{authorName}: {message.Content}";
            return new OllamaMessage(message.AuthorParticipantId == CollaborativeConversation.UserAuthorId ? "user" : "assistant", content);
        })).ToArray();
        var effectiveModelName = route?.Model.ProviderIdentity is { } identity
            ? ProviderModelDescriptor.RequestNameFor(identity.ProviderId, identity.ModelId) :
            string.IsNullOrWhiteSpace(participant.ModelId) ? model.Name : participant.ModelId;
        var parentContext = toolContext;
        var selection = team is not null && route is not null
            ? await CaptureRoleToolsAsync(team, route, request, parentContext, token).ConfigureAwait(false) : null;
        using var scoped = selection is null || selection.Capabilities.Count == 0 ? null :
            await BuildCollaborativeToolContextAsync(conversation, model, parentContext.ConversationGrant,
                parentContext.WorkspaceRoot, selection.Capabilities, parentContext.FilePermission,
                parentContext.CommandPermission, parentContext.BrowserPermission, token, team, selection).ConfigureAwait(false);
        toolContext = scoped ?? parentContext;
        var callBudget = new ToolCallBudget(Math.Clamp(generationOptions?.ActionLimit ?? 24, 1, 100));
        var plan = toolContext.Plan;
        var offered = team is null ? plan?.Definitions.Where(tool => request.EffectiveToolPermissions.Contains(tool.Name)).ToArray() ?? []
            : selection is null ? [] : SelectTeamTools(team, route!, request, toolContext, selection);
        if (team is not null)
        {
            await team.ValidateAsync(token).ConfigureAwait(false);
            offered = await ChatToolSelection.RestrictOfferAsync(offered, model, () =>
                team.Sources.AwaitAsync(team.Sources.Invoke(() => modelPermissions!.GetOriginalPolicyAsync(token))))
                .ConfigureAwait(false);
            offer = ChatTurnOffer.Create(selection, plan, offered, toolContext.PluginBindings,
                generationOptions?.InlineInput, team.Turn.AttachmentIds);
            system.Append(offer.Describe(offered));
            if (offered.Any(tool => tool.Name == DelegateTaskName))
                system.Append("\nUse the assignment tool to request help from another roster member. Only a returned worker result is evidence of completed work.");
        }
        var bounded = messages.ToList();
        async Task<bool> ReviewContextAsync(ChatContextReview candidate)
        {
            if (team is null || team.Policy is null || route is null) return false;
            execution?.Update(ChatExecutionStage.LoadingContext, "Reviewing the context replacement");
            await team.ValidateAsync(token).ConfigureAwait(false);
            await safety.EnsureMayActAsync(conversation.Id, "chat.team-context-review", token).ConfigureAwait(false);
            var approved = await candidate.CheckAsync(model, generationOptions, effort,
                audit => team.Sources.AwaitAsync(team.Sources.Invoke(() => ollama.CompleteAsync(audit, token))),
                token).ConfigureAwait(false);
            await team.ValidateAsync(token).ConfigureAwait(false);
            return approved;
        }
        var budget = new ChatPromptBudget(model, generationOptions, trigger?.Content ?? "", rate,
            team?.Compaction, ReviewContextAsync);
        await budget.FitHistoryAsync(bounded, system.ToString(), offered, window?.Omitted,
            allowCompaction: team is not null && generationOptions?.OriginalPrivateContext is null).ConfigureAwait(false);
        if (offered.Length == 0)
        {
            var ollamaRequest = new OllamaChatRequest(effectiveModelName, bounded, effort,
                system.ToString(), EnableTools: false, Options: generationOptions)
                { GenerationRate = rate, IncludeChatModelIdentity = team is not null };
            if (team is not null && generationOptions?.OriginalPrivateContext is null)
                ollamaRequest = budget.FitRequest(ollamaRequest);
            var reply = new StringBuilder();
            await safety.EnsureMayActAsync(conversation.Id, "chat.collaborative-reply", token).ConfigureAwait(false);
            execution?.Update(ChatExecutionStage.LoadingModel);
            await foreach (var chunk in ollama.StreamChatAsync(ollamaRequest, token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if (reply.Length == 0 && chunk.Length > 0) execution?.Update(ChatExecutionStage.Generating);
                reply.Append(chunk);
                if (visible) team!.Turn.Progress?.Report(ChatStreamEvent.AssistantDelta(replyId, chunk));
            }
            var text = reply.ToString().Trim();
            return (await FinishAsync(text.Length == 0 ? null : text).ConfigureAwait(false), relevance.Relevant);
        }
        var toolText = await RunParticipantToolsAsync(bounded, offered, system.ToString(), token).ConfigureAwait(false);
        if (visible && !string.IsNullOrEmpty(toolText))
            team!.Turn.Progress?.Report(ChatStreamEvent.AssistantDelta(replyId, toolText));
        return (await FinishAsync(toolText).ConfigureAwait(false), relevance.Relevant);

        async Task<string?> RunParticipantToolsAsync(
            IReadOnlyList<OllamaMessage> contextMessages,
            IReadOnlyList<OllamaToolDefinition> offeredTools,
            string systemPrompt,
            CancellationToken turnToken)
        {
            var turns = contextMessages
                .Select(message => new OllamaToolTurn(message.Role, message.Content, Images: message.Images))
                .ToList();
            var participantOperationId = execution?.OperationId ?? Guid.NewGuid();
            var question = visible && team is not null && selection is not null && generationOptions is not null &&
                callBudget.Remaining >= 2 && route?.Profile.Approval != ConversationApprovalLevel.BlockAllActions
                ? await CaptureTeamQuestionAsync(team, selection, participantOperationId, replyId, offeredTools,
                    generationOptions, participantDeadline!, turnToken).ConfigureAwait(false) : null;

            async Task<ToolReply> GenerateAsync(ToolLoop dialogue)
            {
                if (team is not null)
                {
                    await team.ValidateAsync(turnToken).ConfigureAwait(false);
                    await safety.EnsureMayActAsync(conversation.Id, "chat.team-tool-turn", turnToken).ConfigureAwait(false);
                }
                execution?.Update(ChatExecutionStage.Generating);
                var modelRequest = await dialogue.PrepareAsync(new OllamaToolRequest(effectiveModelName, turns,
                    offeredTools, effort, systemPrompt, generationOptions)
                {
                    GenerationRate = rate, IncludeChatModelIdentity = team is not null,
                    AllowAssistantUpdates = updates is not null && offer?.OfferUpdates(callBudget.Used) != false
                }).ConfigureAwait(false);
                if (question is not null && (!await question.CanRetainOriginalOfferAsync(modelRequest).ConfigureAwait(false) ||
                    !await question.CanSendOriginalAnswerAsync().ConfigureAwait(false)))
                    throw new InvalidOperationException("The original team question is no longer current.");
                var response = await ollama.ChatWithToolsAsync(modelRequest, turnToken).ConfigureAwait(false);
                if (team is not null && (response.EffectiveModel is not { } actual ||
                    new ModelProviderIdentity(actual.ProviderId, actual.Name, actual.IsLocal) != model.ProviderIdentity))
                    throw new InvalidOperationException("The actual tool response came from a different assistant model.");
                return dialogue.Receive(modelRequest, response, team is not null);
            }

            // Ordinary steering belongs to this visible participant and this
            // invocation only. Never attach it to a delegated worker, private
            // context, later coordination round or a different model.
            if (visible && request.Round == 1 && request.PrivateNotes.Count == 0 && team?.Receipt is { AttachmentIds.Count: 0 } input &&
                input.Conversation.SpaceId == SpaceRegistry.ChatSpaceId && team.Turn.QuestionSurface is not null &&
                team.Policy is { Snapshot.CapturedContext: null, Snapshot.Policy.Context.SourceOnly: false } &&
                generationOptions is { OriginalPrivateContext: null, OriginalAttachmentInput: null,
                    OriginalPersistentMemoryInput: null, RequireOriginalPrivateContext: false } &&
                model.ProviderIdentity is { } steeringIdentity && updates is not null)
            {
                steering = new(conversation.Id, input.BranchId, input.Message.Id, replyId,
                    participantOperationId, steeringIdentity, turnToken);
                team.Turn.Progress?.Report(new ChatStreamEvent(ChatStreamEventKind.StageChanged, MessageId: replyId)
                    { ProgressOperation = participantOperationId, DisplayProgress = progressClock, Steering = steering });
            }
            var loop = new ToolLoop(callBudget, offeredTools, turns, budget, systemPrompt, replyId)
            {
                Execution = execution, Approvals = remediations, Question = question, Steering = steering, Updates = updates,
                Compact = team is not null && generationOptions?.OriginalPrivateContext is null,
                AllowParallel = team is not null, CardGate = team?.ApprovalGate, Generate = GenerateAsync,
                ValidateUpdate = () => team!.ValidateAsync(turnToken),
                ConsumeQuestion = () => team!.ConsumeAction(route!, false),
                Dispatch = (call, actual, signals, current) =>
                {
                    team?.ConsumeAction(route!, call.Name == DelegateTaskName);
                    execution?.Update(ChatExecutionStage.RunningTool);
                    return call.Name == DelegateTaskName && team is not null && request.TaskId is null
                        ? DelegateAsync(team, parentContext, route!, request, actual!, call,
                            participantOperationId, replyId, execution!, participantDeadline!, current)
                        : ExecuteToolAsync(call, offeredTools, actual, participantOperationId, signals.Activity, current);
                },
                Checkpoint = async item =>
                {
                    if (team is not null)
                        await ChatToolRound.CheckpointAsync(team.Branch, team.Input, participantOperationId,
                            visible ? replyId : participantOperationId, item.Call, item.Result, visible).ConfigureAwait(false);
                    return true;
                }
            };
            await foreach (var signal in loop.RunAsync(turnToken).ConfigureAwait(false))
            {
                if (signal.ToolActivity is { IsRunning: false } activity) activities.Add(activity);
                if (visible) team!.Turn.Progress?.Report(signal);
            }
            updates = loop.Updates;
            if (loop.Interrupted)
                throw new InvalidOperationException("The team question was closed or could not be verified.");
            if (loop.Answer is { } text && !string.IsNullOrWhiteSpace(text)) return text.Trim();
            if (callBudget.Remaining == 0)
                throw new InvalidOperationException("The tool-call limit was reached without a final answer.");
            return null;
        }

        async Task<WorkspaceToolResult> ExecuteToolAsync(
            OllamaToolCall call,
            IReadOnlyList<OllamaToolDefinition> offeredTools,
            ProviderModelDescriptor? actual,
            Guid participantOperationId,
            Action<ToolActivity> publish,
            CancellationToken turnToken, ChatActionDeadline? parentDeadline = null)
        {
            WorkspaceToolResult Fail(string detail) => new(
                new ToolActivity(Guid.NewGuid(), call.Name.Replace('_', ' '), detail, false, TimeSpan.Zero, DateTimeOffset.UtcNow),
                "Tool error: " + detail);
            // Defence in depth: a model-emitted call outside this participant's
            // offered intersection is refused before any runtime dispatch.
            if (!offeredTools.Any(definition => definition.Name == call.Name))
                return Fail("This participant was not offered that tool in this turn.");
            if (plan is null || !plan.TryGetRuntime(call.Name, out var runtime))
                return Fail(toolContext.Plan?.GetUnavailableReason(call.Name) ?? "Tool unavailable.");
            await safety.EnsureMayActAsync(conversation.Id, $"chat.collaborative-tool.{call.Name}", turnToken).ConfigureAwait(false);
            var invocationId = Guid.NewGuid();
            ConversationToolApproval? approval = null;
            var execToken = turnToken;
            try
            {
                if (team is not null)
                {
                    if (actual is null || route is null || selection is null || !selection.Offers(runtime, call.Name) ||
                        _conversationApprovalPolicies is null || conversation.Mode != HavenMode.Chat ||
                        conversation.Kind != ConversationKind.Chat || team.Turn.Progress is null)
                        return Fail("No verified team approval route exists for this action.");
                    await ValidateActorAsync(turnToken).ConfigureAwait(false);
                }
                if (_conversationApprovalPolicies is { } policies &&
                    conversation.Mode == HavenMode.Chat && conversation.Kind == ConversationKind.Chat)
                {
                    if (team is null)
                        approval = await policies.AcquireAsync(conversation, call, runtime,
                            participantOperationId, invocationId, DescribeTool(call, runtime), turnToken).ConfigureAwait(false);
                    else
                    {
                        var ownerId = team.ReplyId(request.TaskId is null ? participant.ParticipantId :
                            collaboration.LeaderParticipantId!);
                        if (route!.Profile.Approval == ConversationApprovalLevel.BlockAllActions ||
                            !Enum.IsDefined(route.Profile.Approval))
                            return Fail("This participant blocks tool actions.");
                        var ask = request.TaskId is not null ||
                            DulcheExecutionPolicyService.Provider(runtime, call.Name) == DulcheExecutionProviderKind.DulcheRitz &&
                                toolContext.CommandPermission != PermissionMode.FullAccess ||
                            DulcheExecutionPolicyService.NeedsReview(route.Profile.Approval, runtime, call) ||
                            runtime is ToolRuntimeKind.Plugin or ToolRuntimeKind.Calendar or ToolRuntimeKind.Mcp ||
                            runtime == ToolRuntimeKind.Browser && toolContext.BrowserPermission == PermissionMode.Ask ||
                            team.Policy is { } space && SpaceRequestPolicyConstraints.RequiresWebApproval(space.Snapshot, runtime, call.Name);
                        approval = await policies.AcquireForDispatchAsync(conversation, call, runtime, participantOperationId,
                            invocationId, $"{participant.DisplayName} — {DescribeTool(call, runtime)}", turnToken,
                            null, ask, team.ApprovalSource(ownerId, execution!, parentDeadline ?? participantDeadline!, ValidateActorAsync))
                            .ConfigureAwait(false);
                    }
                    if (!approval.Allowed)
                    {
                        var detail = approval.Refusal ?? "Conversation approval was withheld.";
                        return ChatToolRound.Trace(call, Fail(detail), approval.Basis);
                    }
                    if (team?.Policy is { } policy &&
                        SpaceRequestPolicyConstraints.RequiresWebApproval(policy.Snapshot, runtime, call.Name) &&
                        DulcheExecutionPolicyService.Provider(runtime, call.Name) == DulcheExecutionProviderKind.DulcheRitz &&
                        approval is not { ExplicitlyApproved: true, Basis: "Allow Once" })
                        throw new UnauthorizedAccessException("This team needs a one-time decision for the device command.");
                    await policies.ValidateAsync(conversation, call, approval, turnToken).ConfigureAwait(false);
                    execToken = approval.Token;
                }
                if (team is not null)
                {
                    await ValidateActorAsync(execToken).ConfigureAwait(false);
                    await safety.EnsureMayActAsync(conversation.Id, $"chat.collaborative-tool.{call.Name}", execToken).ConfigureAwait(false);
                    execToken.ThrowIfCancellationRequested();
                }
                if (execution?.Snapshot.Stage == ChatExecutionStage.WaitingForApproval)
                    execution.Update(ChatExecutionStage.RunningTool);
                var result = runtime switch
                {
                    ToolRuntimeKind.Workspace when toolContext.WorkspaceRoot is not null => await ExecuteWorkspaceAsync(),
                    ToolRuntimeKind.Computer when toolContext.ComputerPass is not null => await toolContext.ComputerPass.ExecuteAsync(call, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Browser when browserTools is not null => await browserTools.ExecuteAsync(call, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Automation when automationTools is not null => await automationTools.ExecuteAsync(call, conversation.Mode, conversation.Id, conversation.ContainerId, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.NativeClock when team is not null && !RuntimeSafetyState.IsSafeMode =>
                        NativeClock.Execute(call, cancellationToken: execToken),
                    ToolRuntimeKind.Mcp when toolContext.Mcp is not null => await toolContext.Mcp.ExecuteAsync(call, toolContext.Capabilities, Approvable(toolContext.CommandPermission), execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Calendar when calendarTools is not null => await calendarTools.ExecuteAsync(call, toolContext.Capabilities, Approvable(toolContext.CommandPermission), execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Boards when _boardsTools is not null => await _boardsTools.ExecuteAsync(call, execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Platform when _platformTools is not null && team is not null && approval is not null =>
                        await _platformTools.ExecuteAsync(call, new PlatformToolInvocation(conversation.Id,
                            team.Turn.Coordination.BranchId, offeredTools, async (nested, ct, cutoff) =>
                            {
                                callBudget.Charge();
                                team.ConsumeAction(route!, false);
                                var inner = await ExecuteToolAsync(nested, offeredTools, actual, participantOperationId, publish, ct, cutoff)
                                    .ConfigureAwait(false);
                                await ChatToolRound.CheckpointAsync(team.Branch, team.Input, participantOperationId,
                                    visible ? replyId : participantOperationId, nested, inner, visible).ConfigureAwait(false);
                                publish(inner.Activity);
                                return inner;
                            }, ChatToolRound.Preview(call, invocationId, approval.Basis,
                                visible ? publish : null), token, team.Commands, parentDeadline ?? participantDeadline, interactive.Token),
                            execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Plugin when pluginTools is not null => await ExecutePluginAsync(),
                    _ => Fail(toolContext.Plan?.GetUnavailableReason(call.Name) ?? "Tool unavailable."),
                };
                approval?.Complete(result);
                return ChatToolRound.Trace(call, result, approval?.Basis ?? "Role policy",
                    runtime is ToolRuntimeKind.Platform or ToolRuntimeKind.Workspace ? invocationId : null);
            }
            finally
            {
                approval?.Dispose();
            }

            async Task ValidateActorAsync(CancellationToken current)
            {
                var catalogue = await team!.ValidateAsync(current).ConfigureAwait(false) ??
                    throw new UnauthorizedAccessException("This team has no original tool selection.");
                await selection!.ValidateAsync(conversation, team.Input, team.Branch, current, catalogue).ConfigureAwait(false);
                if (ModelToolPermissionMap.Map(call.Name) is not null)
                {
                    var policy = await team.Sources.AwaitAsync(team.Sources.Invoke(() =>
                        modelPermissions!.GetOriginalPolicyAsync(current))).ConfigureAwait(false);
                    if (!ModelToolPermissionMap.EvaluateHere(policy, actual!, call.Name).Allowed)
                        throw new UnauthorizedAccessException("The current assistant model cannot perform this action.");
                }
            }

            async Task<WorkspaceToolResult> ExecuteWorkspaceAsync()
            {
                if (checkpoints is not null &&
                    ModelToolPermissionMap.Map(call.Name) == RestrictedModelCapability.EditFiles)
                    await checkpoints.EnsureBeforeMutationAsync(
                        participantOperationId, conversation.Id, conversation.ContainerId,
                        toolContext.WorkspaceRoot!, checkpoints.Mode, execToken).ConfigureAwait(false);
                return await workspaceTools.ExecuteOnBranchAsync(toolContext.WorkspaceRoot!, call, execToken,
                    conversation.Id, conversation.ContainerId, team?.Branch.BranchId, visible && approval is not null
                        ? ChatToolRound.Preview(call, invocationId, approval.Basis, publish) : null).ConfigureAwait(false);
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
    public Task<CollaborativeTurnOutcome> SendCollaborativeAsync(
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
        CancellationToken cancellationToken = default) =>
        SendCollaborativeCoreAsync(conversation, collaboration, prompt, model, effort, conversationToolGrant,
            directedParticipantIds, directedToAllAgents, generationOptions, workspaceRoot, capabilities, filePermission,
            commandPermission, browserPermission, cancellationToken, null);

    private async Task<CollaborativeTurnOutcome> SendCollaborativeCoreAsync(Conversation conversation,
        CollaborativeConversation collaboration, string prompt, ModelDescriptor model, EffortLevel effort,
        IReadOnlySet<string>? conversationToolGrant, IEnumerable<string>? directedParticipantIds, bool directedToAllAgents,
        GenerationOptions? generationOptions, string? workspaceRoot, IReadOnlyCollection<ActiveCapability>? capabilities,
        PermissionMode filePermission, PermissionMode commandPermission, PermissionMode browserPermission,
        CancellationToken cancellationToken, TeamExecution? team)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(model);
        if (team is null && conversations is IConversationCoordinationSource { Coordination: not null })
            throw new InvalidOperationException("The saved Chat branch and its current roster must be admitted together.");
        if (!string.Equals(collaboration.ConversationId, conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Collaborative conversation '{collaboration.ConversationId}' does not name canonical conversation '{conversation.Id:D}'; refusing to persist a turn across conversations.");
        await safety.EnsureMayActAsync(conversation.Id, "chat.collaborative-send", cancellationToken).ConfigureAwait(false);
        using var toolContext = await BuildCollaborativeToolContextAsync(
            conversation, model, conversationToolGrant, workspaceRoot, capabilities,
            filePermission, commandPermission, browserPermission, cancellationToken, team).ConfigureAwait(false);
        var sendGate = new SemaphoreSlim(DefaultMaxConcurrentCollaborativeParticipants, DefaultMaxConcurrentCollaborativeParticipants);
        var activitiesByParticipant = new Dictionary<string, IReadOnlyList<ToolActivity>>(StringComparer.Ordinal);
        var activitiesGate = new object();
        try
        {
            return await collaboration.RunTurnCoreAsync(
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
                taskId: null, keepCompletedChatReplies: team is not null,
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
                        conversation, collaboration, message, model, activities, token, team).ConfigureAwait(false);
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
        if (conversations is IConversationCoordinationSource { Coordination: not null })
            throw new InvalidOperationException("Use a new approved assignment on the current branch. Saved tasks cannot replay permissions.");
        using var toolContext = await BuildCollaborativeToolContextAsync(
            conversation, model, conversationToolGrant, workspaceRoot, capabilities,
            filePermission, commandPermission, browserPermission, cancellationToken).ConfigureAwait(false);
        return await ExecuteAssignmentCoreAsync(conversation, collaboration, taskId, participantId,
            model, effort, conversationToolGrant, generationOptions, toolContext, cancellationToken, null).ConfigureAwait(false);
    }

    private async Task<CollaborativeAssignmentOutcome> ExecuteAssignmentCoreAsync(
        Conversation conversation, CollaborativeConversation collaboration, string taskId, string participantId,
        ModelDescriptor model, EffortLevel effort, IReadOnlySet<string>? conversationToolGrant,
        GenerationOptions? generationOptions, CollaborativeToolContext toolContext, CancellationToken cancellationToken,
        ChatAssignment? authorization, ChatActionDeadline? leadDeadline = null)
    {
        var team = toolContext.Team;
        if ((team is null) != (authorization is null) || authorization is not null &&
            (!ReferenceEquals(authorization.Scope, team!.Turn.Coordination) ||
             !ReferenceEquals(collaboration, team.Roster.Conversation) || team.Input.Id != authorization.InputId ||
             authorization.TaskId != taskId || authorization.WorkerId != participantId ||
             authorization.Scope.Conversation.Id != conversation.Id))
            throw new InvalidOperationException("This assignment does not belong to the current worker and message.");
        await safety.EnsureMayActAsync(conversation.Id, "chat.collaborative-assignment", cancellationToken).ConfigureAwait(false);
        collaboration.BeginAssignmentExecution(taskId, participantId);
        var request = collaboration.AssignmentRequest(taskId, participantId, conversationToolGrant);
        var activities = new List<ToolActivity>();
        var (text, _) = await RunCollaborativeParticipantAsync(
            conversation, collaboration, model, effort, generationOptions,
            toolContext, request, activities, cancellationToken, leadDeadline).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (team is not null)
        {
            await team.ValidateAsync(cancellationToken).ConfigureAwait(false);
            if (activities.Any(activity => !activity.Succeeded))
                throw new InvalidOperationException("A required worker action failed or was refused. The assignment was not completed.");
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            const string reason = "The assigned participant declined the task for this execution.";
            var declined = collaboration.DeclineAssignmentExecution(taskId, participantId, reason);
            return new CollaborativeAssignmentOutcome(
                taskId, participantId, declined.State, null, activities.ToArray(), reason);
        }
        var reply = collaboration.AppendAssignmentReply(participantId, text, request.TriggerMessageId, taskId);
        if (team is null)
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
