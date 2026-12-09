using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Spaces.Chat;
using Xunit;

namespace HavenOS.Apps.Spaces.Tests;

/// <summary>Spaces-controller integration for collaborative turns: the composer draft is admitted
/// through the same controller gates as an ordinary send, forwarded to the backend with its
/// directed routing, and the refreshed conversation state shows exactly the persisted
/// attributed messages. The backend used here is a recording fake; execution through the real
/// ChatSessionService is covered in Haven.Core.Tests.</summary>
public sealed class ChatSpaceCollaborativeTests
{
    private static ModelDescriptor Model(string name) =>
        new(name, 1_000_000, "llama", "7B", "Q4", new HashSet<ToolCapability>(), DateTimeOffset.UtcNow);

    private static CollaborativeParticipant Participant(string id, string displayName) =>
        CollaborativeParticipant.Create(id, displayName, "worker", $"{displayName} instructions", $"memory-{id}", modelId: "shared-model");

    [Fact]
    public async Task Collaborative_turn_forwards_directed_draft_and_refreshes_attributed_messages()
    {
        var backend = new CollaborativeBackend();
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var collaboration = new CollaborativeConversation(id.ToString("D"),
            [Participant("video-participant", "Video"), Participant("coder-participant", "Coder")]);
        collaboration.AddPrivateNote("video-participant", "video-private-note");
        controller.UpdateDraft("team prompt");

        var outcome = await controller.SendCollaborativeAsync(collaboration,
            directedParticipantIds: ["coder-participant"], directedToAllAgents: false);

        Assert.NotNull(outcome);
        Assert.Equal(["coder-participant"], outcome!.RespondedParticipantIds);
        var sent = Assert.Single(backend.CollaborativeSent);
        Assert.Equal("team prompt", sent.Request.Prompt);
        Assert.Equal("model-a", sent.Request.Model.Name);
        Assert.Equal(["coder-participant"], sent.Request.DirectedParticipantIds);
        Assert.False(sent.Request.DirectedToAllAgents);
        Assert.Same(collaboration, sent.Collaboration);
        // Draft consumed, sending cleared, and the refreshed state shows the attributed reply
        // persisted by the backend — never a fabricated unified "team" message.
        Assert.Equal(string.Empty, controller.State.Composer.Draft);
        Assert.False(controller.State.Composer.IsSending);
        var attributed = Assert.Single(controller.State.Conversation!.Messages,
            message => message.Role == MessageRole.Assistant);
        Assert.Equal("Coder", attributed.SpeakerLabel);
        Assert.Equal("coder-work-done", attributed.Content);
    }

    [Fact]
    public async Task Collaborative_turn_for_a_foreign_conversation_is_refused_before_the_backend()
    {
        var backend = new CollaborativeBackend();
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var foreign = new CollaborativeConversation(Guid.NewGuid().ToString("D"),
            [Participant("video-participant", "Video")]);
        controller.UpdateDraft("team prompt");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.SendCollaborativeAsync(foreign));

        Assert.Empty(backend.CollaborativeSent);
        Assert.Equal("team prompt", controller.State.Composer.Draft); // draft preserved on refusal
    }

    [Fact]
    public async Task ExecuteNextAssignment_forwards_oldest_assignment_with_grant_and_refreshes_completion()
    {
        var backend = new CollaborativeBackend();
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var collaboration = new CollaborativeConversation(id.ToString("D"),
        [
            CollaborativeParticipant.Create("video-participant", "Video", "worker", "Video instructions", "memory-video", ["create-video"], modelId: "shared-model"),
            CollaborativeParticipant.Create("coder-participant", "Coder", "worker", "Coder instructions", "memory-coder", ["write_file"], modelId: "shared-model"),
        ]);
        collaboration.AssignTask("task-9", "coder-participant", CollaborativeConversation.UserAuthorId, "Create the file");
        collaboration.AssignTask("task-10", "video-participant", CollaborativeConversation.UserAuthorId, "Cut the video");

        var outcome = await controller.ExecuteNextAssignmentAsync(collaboration);

        Assert.NotNull(outcome);
        Assert.Equal(CollaborativeAssignmentState.Completed, outcome!.State);
        var sent = Assert.Single(backend.AssignmentsSent);
        Assert.Equal("task-9", sent.TaskId); // oldest Assigned record first
        Assert.Equal("coder-participant", sent.ParticipantId);
        Assert.Equal("Create the file", sent.Request.Prompt);
        Assert.Equal("model-a", sent.Request.Model.Name);
        Assert.NotNull(sent.Request.ToolGrant);
        Assert.Contains("write_file", sent.Request.ToolGrant!);
        Assert.Contains("create-video", sent.Request.ToolGrant!); // conversation union; per-participant intersection still applies downstream
        Assert.Same(collaboration, sent.Collaboration);
        Assert.False(controller.State.Composer.IsSending);
        Assert.Equal("Assignment completed", controller.State.Status.Message);
        var attributed = Assert.Single(controller.State.Conversation!.Messages,
            message => message.Role == MessageRole.Assistant);
        Assert.Equal("Coder", attributed.SpeakerLabel);
    }

    [Fact]
    public async Task ExecuteNextAssignment_without_waiting_assignment_returns_null_without_backend_call()
    {
        var backend = new CollaborativeBackend();
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var collaboration = new CollaborativeConversation(id.ToString("D"),
            [Participant("coder-participant", "Coder")]);

        var outcome = await controller.ExecuteNextAssignmentAsync(collaboration);

        Assert.Null(outcome);
        Assert.Empty(backend.AssignmentsSent);
        Assert.Contains("No assigned team tasks are waiting", controller.State.Status.Message, StringComparison.Ordinal);
    }

    private sealed record SentCollaborative(ChatSpaceCollaborativeTurnRequest Request, CollaborativeConversation Collaboration);

    private sealed record SentAssignment(ChatSpaceCollaborativeTurnRequest Request, CollaborativeConversation Collaboration,
        string TaskId, string ParticipantId);

    private sealed record SentProcedure(ChatSpaceCollaborativeTurnRequest Request, CollaborativeConversation Collaboration,
        CollaborativeProcedureGraph Graph);

    [Fact]
    public async Task ExecuteWaitingProcedure_builds_linear_graph_from_waiting_assignments_and_refreshes()
    {
        var backend = new CollaborativeBackend();
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var collaboration = new CollaborativeConversation(id.ToString("D"),
        [
            CollaborativeParticipant.Create("video-participant", "Video", "worker", "Video instructions", "memory-video", ["create-video"], modelId: "shared-model"),
            CollaborativeParticipant.Create("coder-participant", "Coder", "worker", "Coder instructions", "memory-coder", ["write_file"], modelId: "shared-model"),
        ]);
        collaboration.AssignTask("task-9", "coder-participant", CollaborativeConversation.UserAuthorId, "Create the file");
        collaboration.AssignTask("task-10", "video-participant", CollaborativeConversation.UserAuthorId, "Cut the video");
        controller.UpdateDraft("draft stays untouched");

        var outcome = await controller.ExecuteWaitingProcedureAsync(collaboration);

        Assert.NotNull(outcome);
        Assert.True(outcome!.Completed);
        var sent = Assert.Single(backend.ProceduresSent);
        Assert.Same(collaboration, sent.Collaboration);
        Assert.Equal("Create the file", sent.Request.Prompt); // first step description fronts the request
        Assert.Contains("write_file", sent.Request.ToolGrant!);
        Assert.Contains("create-video", sent.Request.ToolGrant!);
        var steps = sent.Graph.TopologicalOrder();
        Assert.Equal(["s1", "s2"], steps.Select(step => step.StepId).ToArray());
        Assert.Equal("task-9", steps[0].TaskId);
        Assert.Equal("coder-participant", steps[0].ParticipantId);
        Assert.Equal("task-10", steps[1].TaskId);
        Assert.Equal(["s1"], steps[1].DependsOnStepIds);
        Assert.Equal("Procedure completed", controller.State.Status.Message);
        Assert.Equal("draft stays untouched", controller.State.Composer.Draft);
        Assert.False(controller.State.Composer.IsSending);
    }

    [Fact]
    public async Task ExecuteProcedure_forwards_explicit_graph_and_reports_stopped_status()
    {
        var backend = new CollaborativeBackend { ProcedureOutcomeToReturn = null };
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var collaboration = new CollaborativeConversation(id.ToString("D"),
            [Participant("coder-participant", "Coder")]);
        collaboration.AssignTask("task-a", "coder-participant", CollaborativeConversation.UserAuthorId, "Step A");
        collaboration.AssignTask("task-b", "coder-participant", CollaborativeConversation.UserAuthorId, "Step B");
        var graph = new CollaborativeProcedureGraph(
        [
            new("sb", "task-b", "coder-participant", "Step B", ["sa"]),
            new("sa", "task-a", "coder-participant", "Step A"),
        ]);
        backend.ProcedureOutcomeToReturn = new CollaborativeProcedureOutcome(
            false,
            [
                new("sa", "task-a", "coder-participant", CollaborativeAssignmentState.Completed, "msg-a", []),
                new("sb", "task-b", "coder-participant", CollaborativeAssignmentState.Declined, null, [], "declined"),
            ],
            "sb", "Step 'sb' ended Declined.");

        var outcome = await controller.ExecuteProcedureAsync(collaboration, graph);

        Assert.NotNull(outcome);
        Assert.False(outcome!.Completed);
        var sent = Assert.Single(backend.ProceduresSent);
        Assert.Same(graph, sent.Graph);
        Assert.Equal("Step A", sent.Request.Prompt);
        Assert.StartsWith("Procedure stopped:", controller.State.Status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteWaitingProcedure_without_waiting_assignments_is_explicit_no_op()
    {
        var backend = new CollaborativeBackend();
        var id = backend.Seed(Guid.NewGuid(), "Team chat").Id;
        var controller = new ChatSpaceController(backend);
        await controller.InitializeAsync(id);
        var collaboration = new CollaborativeConversation(id.ToString("D"),
            [Participant("coder-participant", "Coder")]);

        var outcome = await controller.ExecuteWaitingProcedureAsync(collaboration);

        Assert.Null(outcome);
        Assert.Empty(backend.ProceduresSent);
        Assert.Contains("No assigned team tasks are waiting", controller.State.Status.Message, StringComparison.Ordinal);
    }

    private sealed class CollaborativeBackend : IChatSpaceBackend
    {
        private readonly Dictionary<Guid, ChatSpaceConversationData> _conversations = [];

        internal List<SentCollaborative> CollaborativeSent { get; } = [];
        internal List<SentAssignment> AssignmentsSent { get; } = [];
        internal List<SentProcedure> ProceduresSent { get; } = [];
        internal CollaborativeProcedureOutcome? ProcedureOutcomeToReturn { get; set; }
        internal ChatSpaceModelInventory Inventory { get; set; } = new([Model("model-a"), Model("model-b")], "model-a");

        private static Conversation Record(Guid id, string title) =>
            new(id, HavenMode.Chat, ConversationKind.Chat, title, null, null, false, false,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SpaceId: SpaceRegistry.ChatSpaceId);

        internal Conversation Seed(Guid id, string title)
        {
            var conversation = Record(id, title);
            _conversations[id] = new(conversation, [], [], [], null);
            return conversation;
        }

        public Task<IReadOnlyList<Conversation>> GetRecentChatsAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Conversation>>(_conversations.Values.Select(data => data.Conversation).Take(limit).ToArray());

        public Task<ChatSpaceModelInventory> GetModelInventoryAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Inventory);

        public Task<Conversation> CreateChatAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Seed(Guid.NewGuid(), "New chat"));

        public Task<ChatSpaceConversationData> GetConversationAsync(Guid conversationId, CancellationToken cancellationToken) =>
            Task.FromResult(_conversations[conversationId]);

        public Task SaveDraftAsync(Guid conversationId, Guid? branchId, string content,
            IReadOnlyList<Guid> attachmentIds, CancellationToken cancellationToken)
        {
            var existing = _conversations[conversationId];
            _conversations[conversationId] = existing with
            {
                Draft = string.IsNullOrWhiteSpace(content) && attachmentIds.Count == 0
                    ? null
                    : new ConversationDraft(conversationId, branchId, content, "[]", DateTimeOffset.UtcNow)
            };
            return Task.CompletedTask;
        }

        public Task<MessageAttachment> ImportAttachmentAsync(Guid conversationId, Guid? branchId, string path, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task RemoveAttachmentAsync(Guid conversationId, Guid? branchId, Guid attachmentId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task SendAsync(ChatSpaceTurnRequest request, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CollaborativeTurnOutcome> SendCollaborativeAsync(ChatSpaceCollaborativeTurnRequest request,
            CollaborativeConversation collaboration, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
        {
            CollaborativeSent.Add(new(request, collaboration));
            var now = DateTimeOffset.UtcNow;
            var stray = collaboration.Participants.Single(item => item.ParticipantId == "coder-participant");
            var user = new ChatMessage(Guid.NewGuid(), request.Conversation.Id, MessageRole.User, request.Prompt, null, null, null, now);
            var reply = new ChatMessage(Guid.NewGuid(), request.Conversation.Id, MessageRole.Assistant,
                "coder-work-done", stray.DisplayName, request.Model.Name, "{}", now);
            var existing = _conversations[request.Conversation.Id];
            _conversations[request.Conversation.Id] = existing with { Messages = [.. existing.Messages, user, reply] };
            var outcome = new CollaborativeTurnOutcome(
                collaboration.Messages.ToArray(), ["coder-participant"], [], [], false, 1);
            return Task.FromResult(outcome);
        }

        public Task<CollaborativeAssignmentOutcome> ExecuteAssignmentAsync(ChatSpaceCollaborativeTurnRequest request,
            CollaborativeConversation collaboration, string taskId, string participantId,
            IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
        {
            AssignmentsSent.Add(new(request, collaboration, taskId, participantId));
            var now = DateTimeOffset.UtcNow;
            var stray = collaboration.Participants.Single(item => item.ParticipantId == participantId);
            var reply = new ChatMessage(Guid.NewGuid(), request.Conversation.Id, MessageRole.Assistant,
                "assignment-done", stray.DisplayName, request.Model.Name, "{}", now);
            var existing = _conversations[request.Conversation.Id];
            _conversations[request.Conversation.Id] = existing with { Messages = [.. existing.Messages, reply] };
            return Task.FromResult(new CollaborativeAssignmentOutcome(
                taskId, participantId, CollaborativeAssignmentState.Completed, reply.Id.ToString("D"), []));
        }

        public Task<CollaborativeProcedureOutcome> ExecuteProcedureAsync(ChatSpaceCollaborativeTurnRequest request,
            CollaborativeConversation collaboration, CollaborativeProcedureGraph graph,
            IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
        {
            ProceduresSent.Add(new(request, collaboration, graph));
            if (ProcedureOutcomeToReturn is { } preset) return Task.FromResult(preset);
            var now = DateTimeOffset.UtcNow;
            var first = graph.TopologicalOrder()[0];
            var stray = collaboration.Participants.Single(item => item.ParticipantId == first.ParticipantId);
            var reply = new ChatMessage(Guid.NewGuid(), request.Conversation.Id, MessageRole.Assistant,
                "procedure-done", stray.DisplayName, request.Model.Name, "{}", now);
            var existing = _conversations[request.Conversation.Id];
            _conversations[request.Conversation.Id] = existing with { Messages = [.. existing.Messages, reply] };
            var outcome = new CollaborativeProcedureOutcome(
                true,
                graph.TopologicalOrder().Select(step => new CollaborativeProcedureStepOutcome(
                    step.StepId, step.TaskId, step.ParticipantId, CollaborativeAssignmentState.Completed,
                    reply.Id.ToString("D"), [])).ToArray());
            return Task.FromResult(outcome);
        }

        public Task<ConversationSafetySnapshot> GetSafetySnapshotAsync(Guid conversationId, CancellationToken cancellationToken) =>
            Task.FromResult(new ConversationSafetySnapshot(conversationId, 0, ConversationSafetyState.Active, null, 0));
        public Task<string> GetMessageContentAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken) =>
            Task.FromResult(_conversations[conversationId].Messages.Single(message => message.Id == messageId).Content);
        public Task DeleteMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ForgetMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task EditUserMessageAsync(Guid conversationId, Guid messageId, string content, MessageEditMode mode, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DualModelRun> RunDualAsync(string prompt, ModelDescriptor first, string secondModelName, DuoMode mode, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConversationBranch> CreateBranchAsync(Guid conversationId, Guid messageId, string? name, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SwitchBranchAsync(Guid conversationId, Guid branchId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RegenerateAsync(Guid conversationId, Guid assistantMessageId, ModelDescriptor model, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
