using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Core.Tests;

public sealed partial class ChatSessionToolLoopTests
{
    [Fact]
    public async Task NativeClockUsesRegisteredProductionDispatchAndFreshTurnContext()
    {
        var model = new ModelDescriptor("tools-model", 1, "test", "test", "test",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);
        var provider = new ClockRequestProvider(model);
        var service = new ChatSessionService(new FakeConversations(recordMessages: true), provider,
            new CapabilityPreflightService(), new PermitSafety(),
            new WorkspaceToolRuntime(new TestWorkspaceTools()), new ComputerToolRuntime(new TestComputerTools()));
        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Studio, ConversationKind.StudioChat,
            "Clock", null, null, false, false, now, now);

        var events = new List<ChatStreamEvent>();
        await foreach (var item in service.SendAsync(conversation, "Read current time twice using the clock.",
            model, EffortLevel.Medium, [], "Default", "", DuoMode.Solo, _root, "", "", null,
            CancellationToken.None, explicitCapabilities: [ToolCapability.Tools]))
            events.Add(item);

        Assert.Equal(3, provider.Requests.Count);
        Assert.All(provider.Requests, request =>
        {
            Assert.Contains(request.Tools, tool => tool.Name == NativeClock.ToolName);
            Assert.Contains("[9to1 trusted current-time snapshot]", request.SystemPrompt!);
        });
        var first = Assert.Single(provider.Requests[1].Messages, turn => turn.Role == "tool");
        var second = provider.Requests[2].Messages.Last(turn => turn.Role == "tool");
        Assert.Equal(NativeClock.ToolName, first.ToolName);
        Assert.Equal(NativeClock.ToolName, second.ToolName);
        using var firstJson = JsonDocument.Parse(first.Content);
        using var secondJson = JsonDocument.Parse(second.Content);
        var firstInstant = firstJson.RootElement.GetProperty("utc_instant").GetDateTimeOffset();
        var secondInstant = secondJson.RootElement.GetProperty("utc_instant").GetDateTimeOffset();
        Assert.True(secondInstant > firstInstant);
        Assert.NotEqual(provider.Requests[0].SystemPrompt, provider.Requests[2].SystemPrompt);
        Assert.Equal(2, events.Count(item => item.Kind == ChatStreamEventKind.ToolActivity && item.ToolActivity?.Succeeded == true));
        Assert.Single(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted);
    }

    private sealed class ClockRequestProvider(ModelDescriptor model) : IOllamaClient
    {
        public List<OllamaToolRequest> Requests { get; } = [];
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);
        public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        { await Task.CompletedTask; yield break; }
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(string.Empty);
        public async Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request with { Messages = request.Messages.ToArray(), Tools = request.Tools.ToArray() });
            if (Requests.Count <= 2)
            {
                // A deliberate fixture delay permits testing real wall-clock freshness
                // without changing production timing or requiring a model/GPU.
                if (Requests.Count == 2) await Task.Delay(20, cancellationToken);
                return new("", [new OllamaToolCall(NativeClock.ToolName, new Dictionary<string, JsonElement>())]);
            }
            return new("Clock observations received.", []);
        }
    }
}
