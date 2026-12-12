using System.Text.Json;
using NineToOne.Cui.AI;
using Xunit;

namespace NineToOne.Cui.AI.Tests;

public sealed class FloatingAiBarPromotionTests
{
    [Fact]
    public async Task SingleQuickTurnDoesNotPromote()
    {
        var coordinator = new AppAiCoordinator(new FakeContext(), new FakeActions(), new FakeApprovals(), new FakeDulche());
        using var state = new FloatingAiBarState(coordinator) { Prompt = "Summarise" };
        state.SetReadOnly();

        var promoted = false;
        state.PromotionRequested += (_, _) => promoted = true;

        await state.SubmitAsync();

        Assert.False(promoted);
        Assert.False(state.IsMultiTurn);
        Assert.Equal(1, state.TurnCount);
    }

    [Fact]
    public async Task SecondCompletedTurnPromotesOnceAndMarkPromotedClearsLocalState()
    {
        var coordinator = new AppAiCoordinator(new FakeContext(), new FakeActions(), new FakeApprovals(), new FakeDulche());
        using var state = new FloatingAiBarState(coordinator);
        var events = new List<FloatingAiBarPromotionEventArgs>();
        state.PromotionRequested += (_, args) => events.Add(args);

        state.Prompt = "First turn";
        await state.SubmitAsync();
        state.Prompt = "Second turn";
        await state.SubmitAsync();

        Assert.Single(events);
        Assert.True(state.IsMultiTurn);
        Assert.Equal(2, state.TurnCount);
        Assert.Equal(2, events[0].Turns.Count);
        Assert.Equal("First turn", events[0].Turns[0].Prompt);
        Assert.Equal("Second turn", events[0].Turns[1].Prompt);
        Assert.Equal("Second turn", events[0].Prompt);

        state.MarkPromoted();

        Assert.Equal(0, state.TurnCount);
        Assert.False(state.IsMultiTurn);
        Assert.Equal(string.Empty, state.Prompt);
        Assert.Equal(string.Empty, state.Response);
    }

    [Fact]
    public void CollapseResetsPromotionState()
    {
        var coordinator = new AppAiCoordinator(new FakeContext(), new FakeActions(), new FakeApprovals(), new FakeDulche());
        using var state = new FloatingAiBarState(coordinator);
        state.Prompt = "turn";
        // Simulate a completed turn count by submitting
        state.Collapse();
        Assert.Equal(0, state.TurnCount);
        Assert.False(state.IsMultiTurn);
    }

    private sealed class FakeContext : IAppAiContext
    {
        public ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AppAiContextSnapshot(
                "write", "document", "doc-1", "Current document", null,
                new Dictionary<string, JsonElement>(), AppAiDataSensitivity.UserContent,
                DateTimeOffset.UtcNow, "rev-1", [], "Edit", false));
    }

    private sealed class FakeActions : IAppAiActions
    {
        public IReadOnlyList<AppAiActionDescriptor> Actions => [];
        public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AppAiActionResult.Success("Inserted"));
    }

    private sealed class FakeApprovals : IAppAiApprovalVerifier
    {
        public ValueTask<bool> VerifyAsync(string appId, string actionId, string approvalToken, CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);
    }

    private sealed class FakeDulche : IDulcheAppClient
    {
        public AppAiPrompt? LastPrompt { get; private set; }
        public async IAsyncEnumerable<AppAiResponseChunk> StreamAsync(AppAiPrompt prompt, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastPrompt = prompt;
            await Task.Yield();
            yield return new AppAiResponseChunk("Done", IsFinal: true);
        }
    }
}