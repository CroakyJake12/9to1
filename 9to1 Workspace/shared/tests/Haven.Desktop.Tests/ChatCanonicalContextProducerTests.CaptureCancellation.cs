using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCanonicalContextProducerTests
{
    [Theory]
    [InlineData(false, "canceled")]
    [InlineData(true, "canceled")]
    [InlineData(false, "faulted")]
    [InlineData(true, "faulted")]
    [InlineData(false, "synchronous")]
    [InlineData(true, "synchronous")]
    public async Task Context_capture_preserves_the_actual_source_state_through_stream_and_tools_setup(
        bool tools, string sourceState)
    {
        var token = TestContext.Current.CancellationToken;
        var h = Harness.Create(temporary: true, tools: tools);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        var exact = new OperationCanceledException("Actual context capture source", stopped.Token);
        var captures = 0;
        h.Capture.BeforeCapture = () =>
        {
            captures++;
            if (sourceState == "synchronous") throw exact;
        };
        Task? source = null;
        if (sourceState != "synchronous") h.Capture.OriginalFailureTask = source = sourceState == "canceled"
            ? Task.FromCanceled(stopped.Token) : Task.FromException(exact);

        try
        {
            var original = h.RunAsync("inspect the actual context source");
            var observed = await Record.ExceptionAsync(() => original);
            Assert.NotNull(observed);
            Assert.Equal(1, captures);
            if (sourceState == "canceled")
            {
                Assert.NotNull(source);
                Assert.True(source.IsCanceled);
                Assert.True(original.IsCanceled, observed.ToString());
                Assert.False(original.IsFaulted);
                Assert.Equal(stopped.Token, Assert.IsAssignableFrom<OperationCanceledException>(observed).CancellationToken);
            }
            else
            {
                if (source is not null) Assert.True(source.IsFaulted);
                Assert.True(original.IsFaulted, observed.ToString());
                Assert.False(original.IsCanceled);
                Assert.Contains(OriginalCauses(observed), cause => ReferenceEquals(cause, exact));
            }
            var current = await h.Coordinator.GetAsync(h.Service.CurrentCanonicalTask!.TaskId, token);
            Assert.NotNull(current);
            Assert.Equal(TaskExecutionLifecycle.Suspended, current.State);
            Assert.DoesNotContain(h.Events, value => value.Kind == ChatStreamEventKind.AssistantCompleted);
            Assert.Equal(0, h.Provider.Frames);
            Assert.Equal(0, h.ToolOwner.Preparations);
            Assert.Equal(0, h.Workspace.Effects);
        }
        finally
        {
            // No provider attempt was acquired, but join the real frame owner even
            // when an assertion fails before this test's disposable workspace ends.
            await h.Runtime.CloseAndDrainAsync();
        }
    }
}
