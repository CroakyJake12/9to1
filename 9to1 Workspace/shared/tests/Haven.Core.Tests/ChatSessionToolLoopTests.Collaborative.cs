using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Core.Tests;

/// <summary>Integration controls for the canonical collaborative path: the real
/// ChatSessionService executes directed/broadcast Multi-Agent turns through its own ollama
/// client and conversation repository, with participant attribution persisted and private
/// notes confined to their owner's model request.</summary>
public sealed partial class ChatSessionToolLoopTests
{
    private static CollaborativeParticipant CollaborativeParticipantFor(string id, string displayName, string marker,
        string[]? tools = null)
        => CollaborativeParticipant.Create(id, displayName, "worker", marker, $"memory-{id}", tools, modelId: "shared-model");

    private static ModelDescriptor CollaborativeToolModel() => new("collab-tools-model", 1, "test", "test", "test",
        new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);

    private (ChatSessionService Service, FakeConversations Conversations, ToolCallingOllama Ollama, Conversation Conversation, CollaborativeConversation Collaboration)
        CollaborativeToolFixture(string[] coderTools, string[] videoTools, bool alwaysCall = false)
    {
        var model = CollaborativeToolModel();
        var ollama = new ToolCallingOllama(model, alwaysCall);
        var conversations = new FakeConversations(recordMessages: true);
        var service = new ChatSessionService(
            conversations, ollama, new CapabilityPreflightService(), new PermitSafety(),
            new WorkspaceToolRuntime(new TestWorkspaceTools()), new ComputerToolRuntime(new TestComputerTools()));
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Studio, ConversationKind.StudioChat,
            "Team tools", null, null, false, false, now, now);
        var collaboration = new CollaborativeConversation(conversation.Id.ToString("D"),
        [
            CollaborativeParticipantFor("video-participant", "Video", "VIDEO-MARKER instructions", videoTools),
            CollaborativeParticipantFor("coder-participant", "Coder", "CODER-MARKER instructions", coderTools),
            CollaborativeParticipantFor("lead-participant", "Lead", "LEAD-MARKER instructions", ["write_file"]),
        ]);
        return (service, conversations, ollama, conversation, collaboration);
    }

    [Fact]
    public async Task Collaborative_tool_turn_executes_for_permitted_participant_and_attributes_activity()
    {
        var (service, conversations, ollama, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: ["write_file", "read_file"], videoTools: []);

        var outcome = await service.SendCollaborativeAsync(conversation, collaboration, "create the file",
            CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file", "read_file" },
            workspaceRoot: _root);

        Assert.Contains("coder-participant", outcome.RespondedParticipantIds);
        Assert.Equal("created-by-coder", File.ReadAllText(Path.Combine(_root, "collab-coder.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "collab-video.txt")));

        // Coder loop: first request emits the call, second (with tool result) answers in text.
        var coderToolRequests = ollama.ToolRequests
            .Where(item => item.SystemPrompt.Contains("CODER-MARKER", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, coderToolRequests.Length);
        Assert.All(coderToolRequests, item => Assert.Contains("write_file", item.OfferedTools));
        Assert.DoesNotContain(ollama.ToolRequests, item => item.SystemPrompt.Contains("VIDEO-MARKER", StringComparison.Ordinal));
        Assert.Contains(ollama.TextRequests, item => item.Contains("VIDEO-MARKER", StringComparison.Ordinal));

        var coderReply = Assert.Single(conversations.Messages, message => message.AgentName == "Coder");
        Assert.Equal(MessageRole.Assistant, coderReply.Role);
        Assert.Contains("coder-participant", coderReply.MetadataJson, StringComparison.Ordinal);
        using var metadata = JsonDocument.Parse(coderReply.MetadataJson!);
        var activities = metadata.RootElement.GetProperty("toolActivities");
        var activity = Assert.Single(activities.EnumerateArray());
        Assert.Contains("Wrote a file", activity.GetProperty("Title").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(activity.GetProperty("Succeeded").GetBoolean());

        var videoReply = Assert.Single(conversations.Messages, message => message.AgentName == "Video");
        Assert.Contains("video-participant", videoReply.MetadataJson, StringComparison.Ordinal);
        Assert.DoesNotContain("toolActivities", videoReply.MetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Collaborative_participant_without_tool_permission_gets_no_tools_and_no_execution()
    {
        var (service, _, ollama, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: [], videoTools: []);

        var outcome = await service.SendCollaborativeAsync(conversation, collaboration, "create the file",
            CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file" },
            directedParticipantIds: ["coder-participant"], directedToAllAgents: false,
            workspaceRoot: _root);

        Assert.Equal(["coder-participant"], outcome.RespondedParticipantIds);
        Assert.Empty(ollama.ToolRequests);
        Assert.False(File.Exists(Path.Combine(_root, "collab-coder.txt")));
    }

    [Fact]
    public async Task Collaborative_tool_loop_is_bounded_by_action_limit()
    {
        var (service, conversations, ollama, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: ["write_file"], videoTools: [], alwaysCall: true);

        var outcome = await service.SendCollaborativeAsync(conversation, collaboration, "keep writing",
            CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file" },
            directedParticipantIds: ["coder-participant"], directedToAllAgents: false,
            generationOptions: new GenerationOptions(ActionLimit: 2),
            workspaceRoot: _root);

        Assert.Equal(["coder-participant"], outcome.RespondedParticipantIds);
        Assert.Equal(2, ollama.ToolRequests.Count);
        var reply = Assert.Single(conversations.Messages, message => message.AgentName == "Coder");
        Assert.Contains("tool-call safety limit of 2", reply.Content, StringComparison.Ordinal);
        using var metadata = JsonDocument.Parse(reply.MetadataJson!);
        Assert.Equal(2, metadata.RootElement.GetProperty("toolActivities").GetArrayLength());
    }

    private static (ChatSessionService Service, FakeConversations Conversations, RecordingOllama Ollama, Conversation Conversation, CollaborativeConversation Collaboration)
        CollaborativeFixture()
    {
        var model = new ModelDescriptor("collab-model", 1, "test", "test", "test",
            new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow);
        var ollama = new RecordingOllama(model);
        var conversations = new FakeConversations(recordMessages: true);
        var service = new ChatSessionService(
            conversations, ollama, new CapabilityPreflightService(), new PermitSafety(),
            new WorkspaceToolRuntime(new TestWorkspaceTools()), new ComputerToolRuntime(new TestComputerTools()));
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Chat, ConversationKind.Chat,
            "Team chat", null, null, false, false, now, now);
        var collaboration = new CollaborativeConversation(conversation.Id.ToString("D"),
            [
                CollaborativeParticipantFor("video-participant", "Video", "VIDEO-MARKER instructions"),
                CollaborativeParticipantFor("coder-participant", "Coder", "CODER-MARKER instructions"),
                CollaborativeParticipantFor("lead-participant", "Lead", "LEAD-MARKER instructions"),
            ]);
        return (service, conversations, ollama, conversation, collaboration);
    }

    [Fact]
    public async Task Collaborative_directed_turn_reaches_only_named_participant_and_persists_attribution()
    {
        var (service, conversations, ollama, conversation, collaboration) = CollaborativeFixture();

        var outcome = await service.SendCollaborativeAsync(conversation, collaboration, "only the coder turn",
            new ModelDescriptor("collab-model", 1, "test", "test", "test",
                new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow),
            EffortLevel.Medium, directedParticipantIds: ["coder-participant"], directedToAllAgents: false);

        Assert.Equal(["coder-participant"], outcome.RespondedParticipantIds);
        var request = Assert.Single(ollama.Requests);
        Assert.Contains("CODER-MARKER", request.SystemPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("VIDEO-MARKER", request.SystemPrompt, StringComparison.Ordinal);

        Assert.Equal(2, conversations.Messages.Count);
        Assert.Equal(MessageRole.User, conversations.Messages[0].Role);
        Assert.Equal("only the coder turn", conversations.Messages[0].Content);
        var reply = conversations.Messages[1];
        Assert.Equal(MessageRole.Assistant, reply.Role);
        Assert.Equal("Coder", reply.AgentName);
        Assert.Equal("coder-work-done", reply.Content);
        Assert.Contains("coder-participant", reply.MetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Collaborative_broadcast_keeps_private_notes_inside_owner_request_only()
    {
        var (service, conversations, ollama, conversation, collaboration) = CollaborativeFixture();
        collaboration.AddPrivateNote("video-participant", "video-secret-note");
        var model = new ModelDescriptor("collab-model", 1, "test", "test", "test",
            new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow);

        var outcome = await service.SendCollaborativeAsync(conversation, collaboration, "everyone report",
            model, EffortLevel.Medium);

        Assert.Contains("video-participant", outcome.RespondedParticipantIds);
        Assert.Contains("coder-participant", outcome.RespondedParticipantIds);
        Assert.Contains("lead-participant", outcome.DeclinedParticipantIds); // empty stream = decline, nothing fabricated

        var videoRequest = ollama.Requests.Single(item => item.SystemPrompt.Contains("VIDEO-MARKER", StringComparison.Ordinal));
        var coderRequest = ollama.Requests.Single(item => item.SystemPrompt.Contains("CODER-MARKER", StringComparison.Ordinal));
        Assert.Contains("video-secret-note", videoRequest.SystemPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("video-secret-note", coderRequest.SystemPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain(ollama.Requests.SelectMany(item => item.Messages), text => text.Contains("video-secret-note", StringComparison.Ordinal));

        var attributed = conversations.Messages.Where(message => message.Role == MessageRole.Assistant)
            .Select(message => message.AgentName ?? "").OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(["Coder", "Video"], attributed);
        // Replies that passed relevance classification are stamped relevant for projection.
        Assert.All(conversations.Messages.Where(message => message.Role == MessageRole.Assistant),
            message => Assert.Contains("\"relevant\":true", message.MetadataJson, StringComparison.Ordinal));
        Assert.DoesNotContain(conversations.Messages, message => message.AgentName == "Lead");
    }

    [Fact]
    public async Task Supervisor_executes_assignment_with_tools_and_completes_on_attributed_reply()
    {
        var (service, conversations, _, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: ["write_file"], videoTools: []);
        collaboration.AssignTask("task-1", "coder-participant", CollaborativeConversation.UserAuthorId, "Create the file");

        var outcome = await service.ExecuteAssignmentAsync(conversation, collaboration, "task-1", "coder-participant",
            CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file" },
            workspaceRoot: _root);

        Assert.Equal(CollaborativeAssignmentState.Completed, outcome.State);
        Assert.NotNull(outcome.ReplyMessageId);
        var activity = Assert.Single(outcome.Activities);
        Assert.True(activity.Succeeded);
        Assert.Equal("created-by-coder", File.ReadAllText(Path.Combine(_root, "collab-coder.txt")));

        var record = Assert.Single(collaboration.AssignmentsFor("coder-participant"));
        Assert.Equal(CollaborativeAssignmentState.Completed, record.State);
        Assert.Equal(outcome.ReplyMessageId, record.EvidenceMessageId);
        Assert.Contains(collaboration.Messages, message =>
            message.MessageId == outcome.ReplyMessageId && message.Kind == CollaborativeMessageKind.TaskResult
            && message.AuthorParticipantId == "coder-participant" && message.TaskId == "task-1");

        var persisted = Assert.Single(conversations.Messages, message => message.AgentName == "Coder");
        Assert.Equal("Coder used the file tool.", persisted.Content);
        Assert.Contains("task-1", persisted.MetadataJson, StringComparison.Ordinal);
        Assert.Contains("toolActivities", persisted.MetadataJson, StringComparison.Ordinal);

        // Completed is terminal for the supervisor: re-execution is refused, not replayed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAssignmentAsync(
            conversation, collaboration, "task-1", "coder-participant",
            CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file" },
            workspaceRoot: _root));
    }

    [Fact]
    public async Task Supervisor_records_decline_without_persisting_a_reply()
    {
        var (service, conversations, _, conversation, collaboration) = CollaborativeFixture();
        collaboration.AssignTask("task-decline", "lead-participant", CollaborativeConversation.UserAuthorId, "Plan it");
        var model = new ModelDescriptor("collab-model", 1, "test", "test", "test",
            new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow);

        var outcome = await service.ExecuteAssignmentAsync(conversation, collaboration, "task-decline", "lead-participant",
            model, EffortLevel.Medium);

        Assert.Equal(CollaborativeAssignmentState.Declined, outcome.State);
        Assert.Null(outcome.ReplyMessageId);
        Assert.Contains("declined", outcome.Reason, StringComparison.OrdinalIgnoreCase);
        var record = Assert.Single(collaboration.AssignmentsFor("lead-participant"));
        Assert.Equal(CollaborativeAssignmentState.Declined, record.State);
        Assert.Empty(conversations.Messages);
    }

    [Fact]
    public async Task Supervisor_refuses_unknown_assignment()
    {
        var (service, _, _, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: ["write_file"], videoTools: []);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAssignmentAsync(
            conversation, collaboration, "no-such-task", "coder-participant",
            CollaborativeToolModel(), EffortLevel.Medium, workspaceRoot: _root));
    }

    [Fact]
    public async Task Supervisor_sequences_procedure_steps_with_evidence_per_step()
    {
        var (service, conversations, _, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: ["write_file"], videoTools: []);
        collaboration.AssignTask("task-1", "coder-participant", CollaborativeConversation.UserAuthorId, "Create the file");
        collaboration.AssignTask("task-2", "video-participant", CollaborativeConversation.UserAuthorId, "Summarize it");
        collaboration.AssignTask("task-3", "coder-participant", CollaborativeConversation.UserAuthorId, "Verify it");
        var graph = new CollaborativeProcedureGraph(
        [
            new("s3", "task-3", "coder-participant", "Verify it", ["s2"]),
            new("s1", "task-1", "coder-participant", "Create the file"),
            new("s2", "task-2", "video-participant", "Summarize it", ["s1"]),
        ]);

        var outcome = await service.ExecuteProcedureAsync(conversation, collaboration, graph,
            CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file" },
            workspaceRoot: _root);

        Assert.True(outcome.Completed);
        Assert.Null(outcome.StoppedAtStepId);
        Assert.Equal(["s1", "s2", "s3"], outcome.Steps.Select(step => step.StepId).ToArray());
        Assert.All(outcome.Steps, step =>
        {
            Assert.Equal(CollaborativeAssignmentState.Completed, step.State);
            Assert.NotNull(step.ReplyMessageId);
        });
        Assert.Equal("created-by-coder", File.ReadAllText(Path.Combine(_root, "collab-coder.txt")));
        Assert.All(collaboration.Participants.SelectMany(p => collaboration.AssignmentsFor(p.ParticipantId)),
            record => Assert.Equal(CollaborativeAssignmentState.Completed, record.State));
        var persisted = conversations.Messages.Where(message => message.Role == MessageRole.Assistant).ToArray();
        Assert.Equal(3, persisted.Length);
        Assert.Contains(persisted, message => message.AgentName == "Coder" && message.MetadataJson!.Contains("task-1", StringComparison.Ordinal));
        Assert.Contains(persisted, message => message.AgentName == "Video" && message.MetadataJson!.Contains("task-2", StringComparison.Ordinal));
        Assert.Contains(persisted, message => message.AgentName == "Coder" && message.MetadataJson!.Contains("task-3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Supervisor_stops_at_declined_step_and_blocks_downstream()
    {
        var (service, conversations, _, conversation, collaboration) = CollaborativeFixture();
        collaboration.AssignTask("task-a", "coder-participant", CollaborativeConversation.UserAuthorId, "Code it");
        collaboration.AssignTask("task-b", "lead-participant", CollaborativeConversation.UserAuthorId, "Plan it");
        collaboration.AssignTask("task-c", "video-participant", CollaborativeConversation.UserAuthorId, "Film it");
        var graph = new CollaborativeProcedureGraph(
        [
            new("s1", "task-a", "coder-participant", "Code it"),
            new("s2", "task-b", "lead-participant", "Plan it", ["s1"]),
            new("s3", "task-c", "video-participant", "Film it", ["s2"]),
        ]);
        var model = new ModelDescriptor("collab-model", 1, "test", "test", "test",
            new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow);

        var outcome = await service.ExecuteProcedureAsync(conversation, collaboration, graph, model, EffortLevel.Medium);

        Assert.False(outcome.Completed);
        Assert.Equal("s2", outcome.StoppedAtStepId);
        Assert.Equal(
            [CollaborativeAssignmentState.Completed, CollaborativeAssignmentState.Declined, CollaborativeAssignmentState.Blocked],
            outcome.Steps.Select(step => step.State).ToArray());
        Assert.Equal(CollaborativeAssignmentState.Completed,
            Assert.Single(collaboration.AssignmentsFor("coder-participant")).State);
        Assert.Equal(CollaborativeAssignmentState.Declined,
            Assert.Single(collaboration.AssignmentsFor("lead-participant")).State);
        Assert.Equal(CollaborativeAssignmentState.Blocked,
            Assert.Single(collaboration.AssignmentsFor("video-participant")).State);
        var persisted = Assert.Single(conversations.Messages, message => message.Role == MessageRole.Assistant);
        Assert.Equal("Coder", persisted.AgentName); // declined/blocked steps persist no reply
    }

    [Fact]
    public async Task Supervisor_preflight_refuses_graph_with_missing_assignment_without_executing()
    {
        var (service, conversations, ollama, conversation, collaboration) = CollaborativeToolFixture(
            coderTools: ["write_file"], videoTools: []);
        collaboration.AssignTask("task-1", "coder-participant", CollaborativeConversation.UserAuthorId, "Create the file");
        var graph = new CollaborativeProcedureGraph(
        [
            new("s1", "task-1", "coder-participant", "Create the file"),
            new("s2", "task-missing", "video-participant", "Summarize it", ["s1"]),
        ]);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteProcedureAsync(
            conversation, collaboration, graph, CollaborativeToolModel(), EffortLevel.Medium,
            conversationToolGrant: new HashSet<string> { "write_file" },
            workspaceRoot: _root));

        Assert.Empty(ollama.ToolRequests);
        Assert.Empty(ollama.TextRequests);
        Assert.Empty(conversations.Messages);
        Assert.False(File.Exists(Path.Combine(_root, "collab-coder.txt")));
        Assert.Equal(CollaborativeAssignmentState.Assigned,
            Assert.Single(collaboration.AssignmentsFor("coder-participant")).State);
    }

    [Fact]
    public void Snapshot_restore_preserves_assignment_states_reasons_and_evidence_verbatim()
    {
        // s4.C.a.ii.6.f: node state, assignment identity, evidence and committed effects
        // survive interruption. A Declined/Blocked/Running assignment must never be
        // resurrected as Assigned by message derivation on restore.
        var (_, _, _, _, collaboration) = CollaborativeFixture();

        var doneTrigger = collaboration.AssignTask("task-done", "coder-participant", CollaborativeConversation.UserAuthorId, "Code it");
        collaboration.BeginAssignmentExecution("task-done", "coder-participant");
        var reply = collaboration.AppendAssignmentReply("coder-participant", "coded", doneTrigger.MessageId, "task-done");
        collaboration.CompleteAssignmentExecution("task-done", "coder-participant", reply.MessageId);

        collaboration.AssignTask("task-decline", "lead-participant", CollaborativeConversation.UserAuthorId, "Plan it");
        collaboration.DeclineAssignmentExecution("task-decline", "lead-participant", "outside scope");

        collaboration.AssignTask("task-block", "video-participant", CollaborativeConversation.UserAuthorId, "Film it");
        collaboration.BlockAssignmentExecution("task-block", "video-participant", "dependency not complete");

        collaboration.AssignTask("task-running", "coder-participant", CollaborativeConversation.UserAuthorId, "Ship it");
        collaboration.BeginAssignmentExecution("task-running", "coder-participant");

        var restored = CollaborativeConversation.Restore(collaboration.Snapshot());

        var done = Assert.Single(restored.AssignmentsFor("coder-participant"), record => record.TaskId == "task-done");
        Assert.Equal(CollaborativeAssignmentState.Completed, done.State);
        Assert.Equal(reply.MessageId, done.EvidenceMessageId);
        Assert.Equal(CollaborativeConversation.UserAuthorId, done.AuthorParticipantId);
        Assert.Equal("Code it", done.Description);

        var running = Assert.Single(restored.AssignmentsFor("coder-participant"), record => record.TaskId == "task-running");
        Assert.Equal(CollaborativeAssignmentState.Running, running.State);
        // Running restore is resumable (idempotent begin), Completed restore is terminal.
        Assert.Equal(CollaborativeAssignmentState.Running,
            restored.BeginAssignmentExecution("task-running", "coder-participant").State);
        Assert.Throws<InvalidOperationException>(() => restored.BeginAssignmentExecution("task-done", "coder-participant"));

        var declined = Assert.Single(restored.AssignmentsFor("lead-participant"));
        Assert.Equal(CollaborativeAssignmentState.Declined, declined.State);
        Assert.Equal("outside scope", declined.DeclineReason);

        var blocked = Assert.Single(restored.AssignmentsFor("video-participant"));
        Assert.Equal(CollaborativeAssignmentState.Blocked, blocked.State);
        Assert.Equal("dependency not complete", blocked.DeclineReason);
    }

    [Fact]
    public void Legacy_snapshot_without_assignment_records_still_restores_by_derivation()
    {
        var (_, _, _, _, collaboration) = CollaborativeFixture();
        var trigger = collaboration.AssignTask("task-done", "coder-participant", CollaborativeConversation.UserAuthorId, "Code it");
        collaboration.BeginAssignmentExecution("task-done", "coder-participant");
        var reply = collaboration.AppendAssignmentReply("coder-participant", "coded", trigger.MessageId, "task-done");
        collaboration.CompleteAssignmentExecution("task-done", "coder-participant", reply.MessageId);
        collaboration.AssignTask("task-open", "video-participant", CollaborativeConversation.UserAuthorId, "Film it");

        var legacy = collaboration.Snapshot() with { AssignmentRecords = null };
        var restored = CollaborativeConversation.Restore(legacy);

        var done = Assert.Single(restored.AssignmentsFor("coder-participant"));
        Assert.Equal(CollaborativeAssignmentState.Completed, done.State);
        Assert.Equal(reply.MessageId, done.EvidenceMessageId);
        Assert.Equal(CollaborativeAssignmentState.Assigned,
            Assert.Single(restored.AssignmentsFor("video-participant")).State);
    }

    [Fact]
    public void Restore_refuses_completed_assignment_without_evidence()
    {
        var (_, _, _, _, collaboration) = CollaborativeFixture();
        collaboration.AssignTask("task-done", "coder-participant", CollaborativeConversation.UserAuthorId, "Code it");
        var corrupt = collaboration.Snapshot() with
        {
            AssignmentRecords =
            [
                new CollaborativeAssignmentRecord("task-done", "coder-participant",
                    CollaborativeConversation.UserAuthorId, "Code it",
                    CollaborativeAssignmentState.Completed, 1),
            ],
        };

        Assert.Throws<ArgumentException>(() => CollaborativeConversation.Restore(corrupt));
    }

    private sealed record RecordedChatRequest(string SystemPrompt, IReadOnlyList<string> Messages);

    /// <summary>Records every model request and answers by participant marker in the system
    /// prompt (video/coder reply, everyone else declines with an empty stream).</summary>
    private sealed class RecordingOllama(ModelDescriptor model) : IOllamaClient
    {
        public List<RecordedChatRequest> Requests { get; } = [];

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);

        public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            Requests.Add(new RecordedChatRequest(request.SystemPrompt ?? "",
                request.Messages.Select(message => message.Content).ToArray()));
            if ((request.SystemPrompt ?? "").Contains("VIDEO-MARKER", StringComparison.Ordinal))
                yield return "video-work-done";
            else if ((request.SystemPrompt ?? "").Contains("CODER-MARKER", StringComparison.Ordinal))
                yield return "coder-work-done";
        }

        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) => Task.FromResult(string.Empty);
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new OllamaToolResponse(string.Empty, []));
    }

    private sealed record RecordedToolRequest(string SystemPrompt, IReadOnlyList<string> OfferedTools);

    /// <summary>Tool-loop fake: coder/video call write_file on their first tool turn (lead never
    /// calls); with <paramref name="alwaysCall"/> the marker participant calls on every turn so
    /// the bridge's bounded loop must stop it. Text streaming answers by the same markers.</summary>
    private sealed class ToolCallingOllama(ModelDescriptor model, bool alwaysCall = false) : IOllamaClient
    {
        private readonly Dictionary<string, int> _callsByMarker = new(StringComparer.Ordinal);
        public List<RecordedToolRequest> ToolRequests { get; } = [];
        public List<string> TextRequests { get; } = [];

        private static string Marker(string? systemPrompt) =>
            (systemPrompt ?? "").Contains("CODER-MARKER", StringComparison.Ordinal) ? "coder" :
            (systemPrompt ?? "").Contains("VIDEO-MARKER", StringComparison.Ordinal) ? "video" : "lead";

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);

        public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            TextRequests.Add(request.SystemPrompt ?? "");
            yield return Marker(request.SystemPrompt) switch
            {
                "coder" => "coder text reply",
                "video" => "video text reply",
                _ => "lead text reply",
            };
        }

        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) => Task.FromResult(string.Empty);

        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
        {
            ToolRequests.Add(new RecordedToolRequest(request.SystemPrompt ?? "",
                request.Tools.Select(tool => tool.Name).ToArray()));
            var marker = Marker(request.SystemPrompt);
            var count = _callsByMarker[marker] = _callsByMarker.GetValueOrDefault(marker) + 1;
            if (marker != "lead" && (alwaysCall || count == 1))
            {
                using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    path = $"collab-{marker}.txt",
                    content = $"created-by-{marker}",
                }));
                var call = new OllamaToolCall("write_file",
                    document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone()));
                return Task.FromResult(new OllamaToolResponse(string.Empty, [call]));
            }
            return Task.FromResult(new OllamaToolResponse(marker switch
            {
                "coder" => "Coder used the file tool.",
                "video" => "Video used the file tool.",
                _ => "Lead here.",
            }, []));
        }
    }
}
