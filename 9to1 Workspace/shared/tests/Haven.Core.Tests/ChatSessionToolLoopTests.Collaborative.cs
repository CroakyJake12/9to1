using Haven.Application;
using Haven.Core;

namespace Haven.Core.Tests;

/// <summary>Integration controls for the canonical collaborative path: the real
/// ChatSessionService executes directed/broadcast Multi-Agent turns through its own ollama
/// client and conversation repository, with participant attribution persisted and private
/// notes confined to their owner's model request.</summary>
public sealed partial class ChatSessionToolLoopTests
{
    private static CollaborativeParticipant CollaborativeParticipantFor(string id, string displayName, string marker)
        => CollaborativeParticipant.Create(id, displayName, "worker", marker, $"memory-{id}", modelId: "shared-model");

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
        Assert.DoesNotContain(conversations.Messages, message => message.AgentName == "Lead");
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
}
