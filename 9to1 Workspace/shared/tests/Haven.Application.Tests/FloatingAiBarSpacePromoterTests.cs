using System.Text.Json;
using Haven.Core;
using NineToOne.Cui.AI;
using Xunit;

namespace Haven.Application.Tests;

public sealed class FloatingAiBarSpacePromoterTests
{
    [Fact]
    public async Task PromoteAsync_PersistsAllTurnsAndMarksPromoted()
    {
        var repo = new FakeConversationRepository();
        var promoter = new FloatingAiBarSpacePromoter(repo, spaceId: Guid.NewGuid());
        var coordinator = new AppAiCoordinator(new FakeContext(), new FakeActions(), new FakeApprovals(), new FakeDulche());
        using var bar = new FloatingAiBarState(coordinator);

        bar.Prompt = "First";
        await bar.SubmitAsync(TestContext.Current.CancellationToken);
        bar.Prompt = "Second";
        await bar.SubmitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, bar.Turns.Count);
        Assert.True(bar.IsMultiTurn);

        var args = new FloatingAiBarPromotionEventArgs(bar.Turns.ToArray(), "Second", bar.Response, bar.ContextLabel, bar.AccessMode, bar.ModelSelection);
        await promoter.PromoteAsync(bar, args, TestContext.Current.CancellationToken);

        Assert.Single(repo.Conversations);
        var conv = repo.Conversations[0];
        Assert.True(repo.Messages.Count(m => m.ConversationId == conv.Id) == 4); // 2 user + 2 assistant
        Assert.True(repo.Messages.Count(m => m.Role == MessageRole.User) == 2);
        Assert.True(repo.Messages.Count(m => m.Role == MessageRole.Assistant) == 2);
        Assert.False(bar.IsMultiTurn);
        Assert.Empty(bar.Turns);
    }

    private sealed class FakeContext : IAppAiContext
    {
        public ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AppAiContextSnapshot("write", "document", "doc-1", "Current document", null,
                new Dictionary<string, JsonElement>(), AppAiDataSensitivity.UserContent, DateTimeOffset.UtcNow, "rev-1", [], "Edit", false));
    }
    private sealed class FakeActions : IAppAiActions
    {
        public IReadOnlyList<AppAiActionDescriptor> Actions => [];
        public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AppAiActionResult.Success("Inserted"));
    }
    private sealed class FakeApprovals : IAppAiApprovalVerifier
    {
        public ValueTask<bool> VerifyAsync(string appId, string actionId, string approvalToken, CancellationToken cancellationToken) => ValueTask.FromResult(true);
    }
    private sealed class FakeDulche : IDulcheAppClient
    {
        public async IAsyncEnumerable<AppAiResponseChunk> StreamAsync(AppAiPrompt prompt, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return new AppAiResponseChunk("Done", IsFinal: true);
        }
    }

    private sealed class FakeConversationRepository : IConversationRepository
    {
        public List<Conversation> Conversations { get; } = [];
        public List<ChatMessage> Messages { get; } = [];
        public Task<IReadOnlyList<Conversation>> GetRecentAsync(HavenMode? mode, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Conversation>>(Conversations);
        public Task<Conversation?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Conversations.FirstOrDefault(c => c.Id == id));
        public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(Guid conversationId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ChatMessage>>(Messages.Where(m => m.ConversationId == conversationId).ToList());
        public Task UpsertConversationAsync(Conversation conversation, CancellationToken cancellationToken) { Conversations.Add(conversation); return Task.CompletedTask; }
        public Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken) { Messages.Add(message); return Task.CompletedTask; }
        public Task DeleteConversationAsync(Guid id, CancellationToken cancellationToken) { Conversations.RemoveAll(c => c.Id == id); return Task.CompletedTask; }
    }
}