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
            var mcpDefinitions = mcp is null ? []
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
        var team = toolContext.Team;
        var route = team?.Route(request.ParticipantId);
        var visible = team is not null && request.TaskId is null;
        var replyId = visible ? team!.ReplyId(request.ParticipantId) : Guid.Empty;
        var system = new StringBuilder(participant.Instructions);
        using var timeout = route is null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
        if (route is not null)
        {
            model = route.Model;
            generationOptions = route.Options;
            effort = route.Profile.Effort;
            var interval = route.Profile.TimeLimit ?? TimeSpan.FromMinutes(5);
            if (interval <= TimeSpan.Zero) throw new InvalidOperationException("This assistant has no remaining time.");
            timeout!.CancelAfter(interval < TimeSpan.FromMinutes(5) ? interval : TimeSpan.FromMinutes(5));
            token = timeout.Token;
            await team!.ValidateAsync(token).ConfigureAwait(false);
        }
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
            team.RecordProgress(request, execution, rate, updates);
            return output;
        }
        if (request.PrivateNotes.Count > 0)
            system.Append("\nYour private notes (only you can see these):\n")
                  .AppendJoin("\n", request.PrivateNotes);
        var history = team?.History.Select(row => new OllamaMessage(row.Role == MessageRole.User ? "user" : "assistant",
            row.Content)) ?? [];
        var messages = history.Concat(request.EligibleContext.Select(message =>
        {
            var authorName = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId
                ? "User"
                : collaboration.Participants.FirstOrDefault(item => item.ParticipantId == message.AuthorParticipantId)?.DisplayName ?? message.AuthorParticipantId;
            var content = message.AuthorParticipantId == request.ParticipantId
                ? message.Content
                : $"{authorName}: {message.Content}";
            if (team is not null && message.AuthorParticipantId == CollaborativeConversation.UserAuthorId)
            {
                return new OllamaMessage("user", OriginalAttachmentUserPrompt(content, team.Files?.Context), team.Files?.Images);
            }
            return new OllamaMessage(message.AuthorParticipantId == CollaborativeConversation.UserAuthorId ? "user" : "assistant", content);
        })).ToArray();
        var effectiveModelName = route?.Model.ProviderIdentity is { } identity ? $"{identity.ProviderId}:{identity.ModelId}" :
            string.IsNullOrWhiteSpace(participant.ModelId) ? model.Name : participant.ModelId;
        var parentContext = toolContext;
        var selection = team is not null && route is not null
            ? await CaptureRoleToolsAsync(team, route, request, parentContext, token).ConfigureAwait(false) : null;
        using var scoped = selection is null || selection.Capabilities.Count == 0 ? null :
            await BuildCollaborativeToolContextAsync(conversation, model, parentContext.ConversationGrant,
                parentContext.WorkspaceRoot, selection.Capabilities, parentContext.FilePermission,
                parentContext.CommandPermission, parentContext.BrowserPermission, token, team, selection).ConfigureAwait(false);
        toolContext = scoped ?? parentContext;
        var nestedReceipts = new System.Collections.Concurrent.ConcurrentQueue<ToolActivity>();
        var plan = toolContext.Plan;
        var offered = team is null ? plan?.Definitions.Where(tool => request.EffectiveToolPermissions.Contains(tool.Name)).ToArray() ?? []
            : selection is null ? [] : SelectTeamTools(team, route!, request, toolContext, selection);
        if (team is not null)
        {
            await team.ValidateAsync(token).ConfigureAwait(false);
            system.Append(ChatToolSelection.DescribeOffer(offered));
            if (offered.Any(tool => tool.Name == DelegateTaskName))
                system.Append("\nUse the assignment tool to request help from another roster member. Only a returned worker result is evidence of completed work.");
        }
        var bounded = messages.ToList();
        var budget = new ChatPromptBudget(model, generationOptions, trigger?.Content ?? "", rate);
        budget.FitHistory(bounded, system.ToString(), offered,
            allowCompaction: team is not null && generationOptions?.OriginalPrivateContext is null);
        if (offered.Length == 0)
        {
            var ollamaRequest = new OllamaChatRequest(effectiveModelName, bounded, effort,
                system.ToString(), EnableTools: false, Options: generationOptions)
                { GenerationRate = rate, IncludeChatModelIdentity = team is not null };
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
        var toolText = await RunToolLoopAsync(bounded, offered, system.ToString(), token).ConfigureAwait(false);
        if (visible && !string.IsNullOrEmpty(toolText))
            team!.Turn.Progress?.Report(ChatStreamEvent.AssistantDelta(replyId, toolText));
        return (await FinishAsync(toolText).ConfigureAwait(false), relevance.Relevant);

        async Task<string?> RunToolLoopAsync(
            IReadOnlyList<OllamaMessage> contextMessages,
            IReadOnlyList<OllamaToolDefinition> offeredTools,
            string systemPrompt,
            CancellationToken turnToken)
        {
            var turns = contextMessages
                .Select(message => new OllamaToolTurn(message.Role, message.Content, Images: message.Images))
                .ToList();
            var toolCallLimit = Math.Clamp(generationOptions?.ActionLimit ?? 24, 1, 100);
            var participantOperationId = execution?.OperationId ?? Guid.NewGuid();
            var callsUsed = 0;
            var issued = new HashSet<string>(StringComparer.Ordinal);
            string? finalText = null;
            var question = visible && team is not null && selection is not null && generationOptions is not null &&
                toolCallLimit >= 2 && route?.Profile.Approval != ConversationApprovalLevel.BlockAllActions
                ? await CaptureTeamQuestionAsync(team, selection, participantOperationId, replyId, offeredTools,
                    generationOptions, turnToken).ConfigureAwait(false) : null;
            var ownsCard = false;
            try
            {
            while (callsUsed < toolCallLimit)
            {
                turnToken.ThrowIfCancellationRequested();
                if (team is not null)
                {
                    await team.ValidateAsync(turnToken).ConfigureAwait(false);
                    await safety.EnsureMayActAsync(conversation.Id, "chat.team-tool-turn", turnToken).ConfigureAwait(false);
                }
                execution?.Update(ChatExecutionStage.Generating);
                if (team is not null && generationOptions?.OriginalPrivateContext is null &&
                    budget.FitRound(turns, systemPrompt, offeredTools, question?.HasAnswerContinuation == true))
                {
                    question?.ObserveCompaction(turns);
                    execution?.Update(ChatExecutionStage.LoadingContext, "Compacted earlier steps");
                }
                var modelRequest = new OllamaToolRequest(effectiveModelName, turns, offeredTools, effort, systemPrompt, generationOptions)
                {
                    GenerationRate = rate, IncludeChatModelIdentity = team is not null, AllowAssistantUpdates = updates is not null
                };
                if (question is not null)
                {
                    modelRequest = await question.PrepareRequestAsync(modelRequest).ConfigureAwait(false);
                    if (!await question.CanRetainOriginalOfferAsync(modelRequest).ConfigureAwait(false) ||
                        !await question.CanSendOriginalAnswerAsync().ConfigureAwait(false))
                        throw new InvalidOperationException("The original team question is no longer current.");
                }
                var raw = await ollama.ChatWithToolsAsync(modelRequest, turnToken).ConfigureAwait(false);
                var response = raw;
                if (team is not null)
                {
                    var admitted = offeredTools;
                    if (question is not null)
                    {
                        admitted = question.ObserveActualOffer(modelRequest, raw, offeredTools, out var refused);
                        if (refused) throw new InvalidDataException("The model returned an unbound or mixed question call.");
                    }
                    response = ChatToolSelection.RequireOfferedResponse(raw, admitted, issued, toolCallLimit - callsUsed);
                    var actual = response.EffectiveModel!;
                    if (new ModelProviderIdentity(actual.ProviderId, actual.Name, actual.IsLocal) != model.ProviderIdentity)
                        throw new InvalidOperationException("The actual tool response came from a different assistant model.");
                    if (question?.TryObserveOriginalFollowUp(modelRequest, raw) == true)
                    {
                        await question.AdvanceAsync().ConfigureAwait(false);
                        if (ownsCard) { team.ApprovalGate.Release(); ownsCard = false; }
                    }
                }
                var assistantTurn = new OllamaToolTurn("assistant", response.Content ?? "", response.ToolCalls);
                turns.Add(assistantTurn);
                if (question is { HasQuestion: true, HasAnswerContinuation: false } && team is not null &&
                    response.ToolCalls is [{ Name: OriginalQuestionToolCandidate.ToolName }])
                {
                    if (callsUsed + 1 >= toolCallLimit)
                        throw new InvalidOperationException("The assistant needs another step to use your answer.");
                    callsUsed++;
                    team.ConsumeAction(route!, false);
                    await team.ApprovalGate.WaitAsync(turnToken).ConfigureAwait(false);
                    ownsCard = true;
                    if (!await question.PresentAsync().ConfigureAwait(false))
                        throw new InvalidOperationException("The question is no longer visible in this conversation.");
                    execution!.Update(ChatExecutionStage.WaitingForAnswer);
                    var answer = await question.WaitForAnswerAsync(assistantTurn).ConfigureAwait(false);
                    if (answer.Result is not { } result)
                    {
                        execution.Cancel();
                        throw new InvalidOperationException("Question closed. No answer was sent.");
                    }
                    turns.Add(result);
                    execution.Update(ChatExecutionStage.Preparing, "Continuing with your answer");
                    continue;
                }
                if (response.ToolCalls.Count == 0)
                {
                    finalText = response.Content;
                    break;
                }
                if (team is not null && updates is not null && updates.TryAppend(response, out var nextUpdates) &&
                    !ReferenceEquals(updates, nextUpdates))
                {
                    await team.ValidateAsync(turnToken).ConfigureAwait(false);
                    turnToken.ThrowIfCancellationRequested();
                    updates = nextUpdates;
                    team.Turn.Progress!.Report(ChatStreamEvent.Update(updates));
                    turnToken.ThrowIfCancellationRequested();
                }
                var batch = response.ToolCalls.Take(toolCallLimit - callsUsed).ToArray();
                callsUsed += batch.Length;
                var results = await ChatToolRound.RunAsync(batch, call =>
                {
                    team?.ConsumeAction(route!, call.Name == DelegateTaskName);
                    execution?.Update(ChatExecutionStage.RunningTool);
                    return call.Name == DelegateTaskName && team is not null && request.TaskId is null
                        ? DelegateAsync(team, parentContext, route!, request, response.EffectiveModel!, call,
                            participantOperationId, replyId, execution!, turnToken)
                        : ExecuteToolAsync(call, offeredTools, response.EffectiveModel, participantOperationId, turnToken);
                }, async item =>
                {
                    if (team is not null)
                        await ChatToolRound.CheckpointAsync(team.Branch, team.Input, participantOperationId,
                            visible ? replyId : participantOperationId, item.Call, item.Result, visible).ConfigureAwait(false);
                    if (visible) team!.Turn.Progress?.Report(ChatStreamEvent.Activity(replyId, item.Result.Activity));
                }, team is not null, turnToken).ConfigureAwait(false);
                while (nestedReceipts.TryDequeue(out var nested)) activities.Add(nested);
                foreach (var item in results)
                {
                    activities.Add(item.Result.Activity);
                    budget.Record(item.Call, item.Result);
                    turns.Add(item.ToTurn());
                }
            }
            }
            finally
            {
                try { if (question is not null) await question.ReleaseAsync().ConfigureAwait(false); }
                finally { if (ownsCard) team!.ApprovalGate.Release(); }
            }
            if (team is not null && string.IsNullOrWhiteSpace(finalText))
            {
                if (callsUsed >= toolCallLimit)
                    throw new InvalidOperationException("The tool-call limit was reached without a final answer.");
                return null;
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
            ProviderModelDescriptor? actual,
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
                            participantOperationId, invocationId, DescribeTool(call), turnToken).ConfigureAwait(false);
                    else
                    {
                        var ownerId = team.ReplyId(request.TaskId is null ? participant.ParticipantId :
                            collaboration.LeaderParticipantId!);
                        if (route!.Profile.Approval == ConversationApprovalLevel.BlockAllActions)
                            return Fail("This participant blocks tool actions.");
                        var ask = request.TaskId is not null ||
                            DulcheExecutionPolicyService.Provider(runtime, call.Name) == DulcheExecutionProviderKind.DulcheRitz &&
                                toolContext.CommandPermission != PermissionMode.FullAccess ||
                            route!.Profile.Approval == ConversationApprovalLevel.AlwaysAsk ||
                            runtime is ToolRuntimeKind.Plugin or ToolRuntimeKind.Calendar or ToolRuntimeKind.Mcp ||
                            runtime == ToolRuntimeKind.Browser && toolContext.BrowserPermission == PermissionMode.Ask ||
                            route.Profile.Approval == ConversationApprovalLevel.AllowBasicCommands &&
                                ConversationApprovalPolicyService.Risk(runtime, call.Name) >= CapabilityRiskClass.Consequential ||
                            team.Policy is { } space && SpaceRequestPolicyConstraints.RequiresWebApproval(space.Snapshot, runtime, call.Name);
                        approval = await policies.AcquireForDispatchAsync(conversation, call, runtime, participantOperationId,
                            invocationId, $"{participant.DisplayName} — {DescribeTool(call)}", turnToken,
                            null, ask, team.ApprovalSource(ownerId, execution!, ValidateActorAsync))
                            .ConfigureAwait(false);
                    }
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
                            team.Turn.Coordination.BranchId, offeredTools, async (nested, ct) =>
                            {
                                team.ConsumeAction(route!, false);
                                var inner = await ExecuteToolAsync(nested, offeredTools, actual, participantOperationId, ct)
                                    .ConfigureAwait(false);
                                await ChatToolRound.CheckpointAsync(team.Branch, team.Input, participantOperationId,
                                    visible ? replyId : participantOperationId, nested, inner, visible).ConfigureAwait(false);
                                nestedReceipts.Enqueue(inner.Activity);
                                if (visible) team.Turn.Progress?.Report(ChatStreamEvent.Activity(replyId, inner.Activity));
                                return inner;
                            }, ChatToolRound.Preview(call, invocationId, approval.Basis,
                                visible ? item => team.Turn.Progress?.Report(ChatStreamEvent.Activity(replyId, item)) : null)),
                            execToken).ConfigureAwait(false),
                    ToolRuntimeKind.Plugin when pluginTools is not null => await ExecutePluginAsync(),
                    _ => Fail(toolContext.Plan?.GetUnavailableReason(call.Name) ?? "Tool unavailable."),
                };
                approval?.Complete(result);
                return ChatToolRound.Trace(call, result, approval?.Basis ?? "Role policy",
                    runtime == ToolRuntimeKind.Platform ? invocationId : null);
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
                if (ModelToolPermissionMap.Map(call.Name) is { } restricted)
                {
                    var permission = await modelPermissions!.EvaluateAsync(actual!, restricted,
                        acrossMesh: actual!.ProviderId == MeshRemoteModelProvider.MeshProviderId, current).ConfigureAwait(false);
                    if (!permission.Allowed)
                        throw new InvalidOperationException("The current assistant model cannot perform this action.");
                }
            }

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
        ChatAssignment? authorization)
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
            toolContext, request, activities, cancellationToken).ConfigureAwait(false);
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
