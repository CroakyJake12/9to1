using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using NineToOne.Cui.AI;

namespace Haven.Core.Tests;

public sealed partial class ChatSessionToolLoopTests
{
    private static readonly ModelDescriptor ReviewTextModel = new(
        "review-text-model", 1, "cloud", "test", "test",
        new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Streaming },
        DateTimeOffset.UtcNow);

    private static readonly ModelDescriptor ReviewToolModel = new(
        "review-tool-model", 1, "cloud", "test", "test",
        new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools, ToolCapability.Streaming },
        DateTimeOffset.UtcNow);

    private static GenerationOptions OutcomeOptions(ModelOutcome outcome) =>
        new(0.2, 32768, 24) { RequestedOutcome = outcome };

    [Fact]
    public async Task Ordinary_conversation_streams_directly_without_review_envelope()
    {
        var ollama = new ScriptedStreamOllama(ReviewTextModel,
        [
            ["\x00T:greeting ", "Hey! ", "**How can I help?**"]
        ]);
        var service = CreateReviewService(ollama);
        var events = await CollectAsync(service, ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.QuickResponse));

        Assert.Single(ollama.Requests);
        Assert.Contains(events, item => item.Kind == ChatStreamEventKind.ThinkingDelta && item.Thinking == "greeting ");
        var deltas = string.Concat(events.Where(item => item.Kind == ChatStreamEventKind.AssistantDelta).Select(item => item.Delta));
        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal("Hey! **How can I help?**", deltas);
        Assert.Equal("Hey! **How can I help?**", completed.Content);
    }

    [Fact]
    public async Task Review_turn_unwraps_echoed_orchestration_envelope_with_markdown_and_emoji()
    {
        const string finalAnswer = "## Hey! 👋\n\nWhat can I **help** you with today?";
        var ollama = new ScriptedStreamOllama(ReviewTextModel,
        [
            ["\x00T:drafting ", "Hey there"],
            ["\x00T:checking ", JsonSerializer.Serialize(new
            {
                objective = "hi",
                corrections = Array.Empty<string>(),
                result = finalAnswer,
                actions = Array.Empty<object>(),
                actionBudgetReached = false
            })]
        ]);
        var service = CreateReviewService(ollama);
        var events = await CollectAsync(service, ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse));

        Assert.Equal(2, ollama.Requests.Count);
        Assert.Contains("Never return the JSON review packet wrapper.", ollama.Requests[1].SystemPrompt);
        Assert.Contains(events, item => item.Kind == ChatStreamEventKind.ThinkingDelta && item.Thinking == "drafting ");
        Assert.DoesNotContain(events, item => item.Kind == ChatStreamEventKind.ThinkingDelta && item.Thinking == "checking ");
        var deltas = string.Concat(events.Where(item => item.Kind == ChatStreamEventKind.AssistantDelta).Select(item => item.Delta));
        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal(finalAnswer, deltas);
        Assert.Equal(finalAnswer, completed.Content);
    }

    [Fact]
    public async Task Review_turn_unwraps_fenced_reordered_envelope_and_unicode_escapes()
    {
        var ollama = new ScriptedStreamOllama(ReviewTextModel,
        [
            ["draft"],
            ["""
             ```json
             {
               "actionBudgetReached": false,
               "actions": [],
               "result": "Hey! \uD83D\uDC4B **Ready.**",
               "corrections": [],
               "objective": "hi"
             }
             ```
             """]
        ]);
        var service = CreateReviewService(ollama);
        var events = await CollectAsync(service, ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse));

        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal("Hey! 👋 **Ready.**", completed.Content);
    }

    [Fact]
    public async Task Review_turn_chunks_streaming_envelope_before_unwrapping()
    {
        var envelope = JsonSerializer.Serialize(new
        {
            objective = "hi",
            corrections = Array.Empty<string>(),
            result = "Split stream result",
            actions = Array.Empty<object>(),
            actionBudgetReached = false
        });
        var ollama = new ScriptedStreamOllama(ReviewTextModel,
        [
            ["initial"],
            [envelope[..12], envelope[12..35], envelope[35..]]
        ]);
        var service = CreateReviewService(ollama);
        var events = await CollectAsync(service, ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse));

        var deltaEvents = events.Where(item => item.Kind == ChatStreamEventKind.AssistantDelta).ToList();
        var single = Assert.Single(deltaEvents);
        Assert.Equal("Split stream result", single.Delta);
        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal("Split stream result", completed.Content);
    }

    [Fact]
    public async Task Multi_pass_review_unwraps_first_pass_so_second_pass_is_not_double_wrapped()
    {
        var ollama = new ScriptedStreamOllama(ReviewTextModel,
        [
            ["rough draft"],
            [JsonSerializer.Serialize(new
            {
                objective = "explain",
                corrections = Array.Empty<string>(),
                result = "First improved answer",
                actions = Array.Empty<object>(),
                actionBudgetReached = false
            })],
            [JsonSerializer.Serialize(new
            {
                objective = "explain",
                corrections = Array.Empty<string>(),
                result = "Second final answer",
                actions = Array.Empty<object>(),
                actionBudgetReached = false
            })]
        ]);
        var service = CreateReviewService(ollama);
        var events = await CollectAsync(service, ChatConversation(), "explain", ReviewTextModel, OutcomeOptions(ModelOutcome.ThoroughResponse));

        Assert.Equal(3, ollama.Requests.Count);
        using var pass2Payload = JsonDocument.Parse(ollama.Requests[2].Messages.Single().Content);
        Assert.Equal("First improved answer", pass2Payload.RootElement.GetProperty("result").GetString());
        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal("Second final answer", completed.Content);
    }

    [Fact]
    public async Task Adjustable_reasoning_skips_software_review_passes()
    {
        const string userJson = "{\"status\":\"ok\",\"value\":42}";
        var ollama = new ScriptedStreamOllama(ReviewTextModel,
        [
            [userJson]
        ]);
        var service = new ChatSessionService(
            new FakeConversations(), ollama, new CapabilityPreflightService(), new PermitSafety(),
            new WorkspaceToolRuntime(new TestWorkspaceTools()), new ComputerToolRuntime(new TestComputerTools()),
            reasoningSelection: new FixedReasoningReader(new ChatReasoningBinding(
                "cloud", ReviewTextModel.Name, null, null, null, "Global", null, "route-1", 1, "high") { Adjustable = true }));

        var events = await CollectAsync(service, ChatConversation(), "return json", ReviewTextModel, OutcomeOptions(ModelOutcome.ThoroughResponse));

        Assert.Single(ollama.Requests);
        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal(userJson, completed.Content);
    }

    [Fact]
    public async Task Legitimate_user_requested_json_is_preserved_in_normal_and_review_turns()
    {
        const string normalJson = "{\"objective\":\"hi\",\"corrections\":[],\"result\":\"literal\",\"actions\":[],\"actionBudgetReached\":false}";
        var normalOllama = new ScriptedStreamOllama(ReviewTextModel, [[normalJson]]);
        var normalEvents = await CollectAsync(CreateReviewService(normalOllama), ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.QuickResponse));
        Assert.Equal(normalJson, Assert.Single(normalEvents, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!.Content);

        const string sampleSchema = "{\"objective\":\"example\",\"corrections\":[],\"result\":\"sample\",\"actions\":[],\"actionBudgetReached\":false}";
        var reviewOllama = new ScriptedStreamOllama(ReviewTextModel, [["draft"], [sampleSchema]]);
        var reviewEvents = await CollectAsync(CreateReviewService(reviewOllama), ChatConversation(), "Give me a sample JSON object", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse));
        Assert.Equal(sampleSchema, Assert.Single(reviewEvents, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!.Content);

        const string innerJson = "{\"name\":\"Alice\",\"role\":\"Admin\"}";
        var wrappedInnerOllama = new ScriptedStreamOllama(ReviewTextModel,
        [
            ["draft"],
            [JsonSerializer.Serialize(new
            {
                objective = "return Alice as JSON",
                corrections = Array.Empty<string>(),
                result = innerJson,
                actions = Array.Empty<object>(),
                actionBudgetReached = false
            })]
        ]);
        var wrappedInnerEvents = await CollectAsync(CreateReviewService(wrappedInnerOllama), ChatConversation(), "return Alice as JSON", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse));
        Assert.Equal(innerJson, Assert.Single(wrappedInnerEvents, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!.Content);
    }

    [Fact]
    public async Task Tool_execution_review_unwraps_matching_action_envelope_and_preserves_activity_metadata()
    {
        var toolOllama = new ScriptedToolAndReviewOllama(ReviewToolModel, request =>
        {
            using var payload = JsonDocument.Parse(request.Messages.Single().Content);
            var actions = payload.RootElement.GetProperty("actions").EnumerateArray().Select(item => new
            {
                Title = item.GetProperty("Title").GetString()!,
                Succeeded = item.GetProperty("Succeeded").GetBoolean(),
                HasDeferredInvocations = item.GetProperty("HasDeferredInvocations").GetBoolean()
            }).ToArray();
            Assert.NotEmpty(actions);
            return JsonSerializer.Serialize(new
            {
                objective = payload.RootElement.GetProperty("objective").GetString(),
                corrections = Array.Empty<string>(),
                result = "Created and verified `tool-loop.txt`.",
                actions,
                actionBudgetReached = payload.RootElement.GetProperty("actionBudgetReached").GetBoolean()
            });
        });
        var conversations = new FakeConversations(recordMessages: true);
        var service = new ChatSessionService(
            conversations, toolOllama, new CapabilityPreflightService(), new PermitSafety(),
            new WorkspaceToolRuntime(new TestWorkspaceTools()), new ComputerToolRuntime(new TestComputerTools()));
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Studio, ConversationKind.StudioChat, "Tools", null, null, false, false, now, now);

        var events = await CollectAsync(service, conversation, "Create the file", ReviewToolModel, OutcomeOptions(ModelOutcome.CarefulResponse), workspaceRoot: _root);

        Assert.Equal("created", await File.ReadAllTextAsync(Path.Combine(_root, "tool-loop.txt")));
        var toolEvent = Assert.Single(events, item => item.Kind == ChatStreamEventKind.ToolActivity && item.ToolActivity?.Succeeded == true);
        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal("Created and verified `tool-loop.txt`.", completed.Content);
        Assert.True(completed.Metadata.TryGetValue("toolActivities", out var activities));
        Assert.Contains(activities.EnumerateArray(), item => item.GetProperty("Id").GetGuid() == toolEvent.ToolActivity!.Id);
    }

    [Theory]
    [InlineData("{\"objective\":\"hi\",\"corrections\":[],\"result\":\"truncated")]
    [InlineData("{\"objective\":\"hi\",\"corrections\":[],\"result\":123,\"actions\":[],\"actionBudgetReached\":false}")]
    [InlineData("{\"objective\":\"hi\",\"corrections\":[],\"result\":\"ok\",\"actions\":[],\"actionBudgetReached\":false,\"extra\":true}")]
    [InlineData("{\"objective\":\"hi\",\"objective\":\"hi\",\"corrections\":[],\"result\":\"dup\",\"actions\":[],\"actionBudgetReached\":false}")]
    [InlineData("```xml\n{\"objective\":\"hi\",\"corrections\":[],\"result\":\"xml\",\"actions\":[],\"actionBudgetReached\":false}\n```")]
    public async Task Malformed_or_non_envelope_review_outputs_are_preserved_without_crashing(string output)
    {
        var ollama = new ScriptedStreamOllama(ReviewTextModel, [["draft"], [output]]);
        var service = CreateReviewService(ollama);
        var events = await CollectAsync(service, ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse));

        var completed = Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted).Message!;
        Assert.Equal(output, completed.Content);
    }

    [Fact]
    public async Task Echoed_envelope_with_empty_result_throws_no_reviewed_answer()
    {
        var emptyEnvelope = JsonSerializer.Serialize(new
        {
            objective = "hi",
            corrections = Array.Empty<string>(),
            result = "   ",
            actions = Array.Empty<object>(),
            actionBudgetReached = false
        });
        var ollama = new ScriptedStreamOllama(ReviewTextModel, [["draft"], [emptyEnvelope]]);
        var service = CreateReviewService(ollama);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CollectAsync(service, ChatConversation(), "hi", ReviewTextModel, OutcomeOptions(ModelOutcome.CarefulResponse)));
        Assert.Equal("The model returned no reviewed answer.", error.Message);
    }

    private ChatSessionService CreateReviewService(IOllamaClient ollama) =>
        new(new FakeConversations(), ollama, new CapabilityPreflightService(), new PermitSafety(),
            new WorkspaceToolRuntime(new TestWorkspaceTools()), new ComputerToolRuntime(new TestComputerTools()));

    private static Conversation ChatConversation()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), HavenMode.Chat, ConversationKind.Chat, "Test", null, null, false, true, now, now);
    }

    private static async Task<List<ChatStreamEvent>> CollectAsync(
        ChatSessionService service, Conversation conversation, string prompt, ModelDescriptor model,
        GenerationOptions options, string? workspaceRoot = null)
    {
        var events = new List<ChatStreamEvent>();
        await foreach (var item in service.SendAsync(
                           conversation, prompt, model, EffortLevel.Medium, [], "Deepseek", "",
                           DuoMode.Solo, workspaceRoot, "", "", null, CancellationToken.None, generationOptions: options))
            events.Add(item);
        return events;
    }

    private sealed class FixedReasoningReader(ChatReasoningBinding binding) : IChatReasoningSelectionReader
    {
        public Task<ChatReasoningBinding?> ResolveAsync(ChatReasoningSelectionQuery query, CancellationToken cancellationToken) =>
            Task.FromResult<ChatReasoningBinding?>(binding);
    }

    private sealed class ScriptedStreamOllama(ModelDescriptor model, IReadOnlyList<string[]> responses) : IOllamaClient
    {
        private int _index;
        public List<OllamaChatRequest> Requests { get; } = [];
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);
        public async IAsyncEnumerable<string> StreamChatAsync(
            OllamaChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var chunks = responses[_index++];
            foreach (var chunk in chunks)
            {
                await Task.Yield();
                yield return chunk;
            }
        }
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ScriptedToolAndReviewOllama(ModelDescriptor model, Func<OllamaChatRequest, string> reviewReply) : IOllamaClient
    {
        private int _toolRequests;
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);
        public async IAsyncEnumerable<string> StreamChatAsync(
            OllamaChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return reviewReply(request);
        }
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
        {
            _toolRequests++;
            if (_toolRequests == 1)
            {
                using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    path = "tool-loop.txt",
                    content = "created"
                }));
                var args = document.RootElement.EnumerateObject()
                    .ToDictionary(property => property.Name, property => property.Value.Clone());
                return Task.FromResult(new OllamaToolResponse(
                    string.Empty,
                    [new OllamaToolCall("write_file", args)]));
            }
            return Task.FromResult(new OllamaToolResponse("Created and verified the file.", []));
        }
    }
}
