using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Received_steering_enters_only_the_actual_approved_unstarted_continuation_request(bool temporary)
    {
        await using var rig = new Rig(temporary, originalResponseRegistration: true);
        var token = TestContext.Current.CancellationToken;
        await rig.RunAsync(false);
        var original = rig.Service.CurrentCanonicalTask!;
        var originalWire = Assert.Single(rig.Capture.ChatWire);
        var instruction = "  actually password=fictional-resume-steer\n" + new string('x', 700) + "\nkeep the last exact requirement  ";
        var received = await rig.Tasks.SubmitFollowUpAsync(original.TaskId, instruction, TaskFollowUpMode.Steer, null, null, token);
        Assert.Equal(TaskExecutionLifecycle.Suspended, received.Snapshot.State);
        Assert.Equal(SteerInstructionState.Received, received.Steer!.State);
        Assert.Null(received.Steer.Application);
        Assert.Equal(temporary ? null : instruction, received.Steer.Instruction);
        var waiting = Assert.Single(rig.Stream, value => value.Kind == ChatStreamEventKind.PermissionRequired).PermissionRequest!;
        await rig.Owner.ApproveOriginalAsync(waiting.Id, token);
        Assert.Equal(0, rig.Client.Dispatches);
        Assert.Null(Assert.Single((await rig.Tasks.GetAsync(original.TaskId, token))!.Steers).Application);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Capture.ApprovedProviderBody = async _ => { entered.TrySetResult(); await release.Task; return false; };
        rig.Client.RunApprovedOwnedFrame = true;
        async Task ContinueAsync()
        {
            await foreach (var _ in rig.Service.ContinueUnstartedOriginalAsync(original.TaskId, original.ExecutionId, token)) { }
        }
        var continuation = ContinueAsync();
        try
        {
            // Surface an original refusal immediately rather than misreporting it as a held-provider timeout.
            var reached = await Task.WhenAny(entered.Task, continuation).WaitAsync(TimeSpan.FromSeconds(5), token);
            if (ReferenceEquals(reached, continuation)) await continuation;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var request = Assert.IsType<OllamaChatRequest>(rig.Capture.ApprovedResponseRequest);
            Assert.Single(request.Messages, message => message.Role == "user" && message.Content == instruction);
            Assert.Equal(original.TaskId, request.ExecutionContext!.TaskId);
            Assert.Equal(original.ExecutionId, request.ExecutionContext.ExecutionId);
            Assert.Equal(originalWire, rig.Capture.ChatWire[0]);
            Assert.DoesNotContain("fictional-resume-steer", originalWire, StringComparison.Ordinal);
            var applied = Assert.Single((await rig.Tasks.GetAsync(original.TaskId, token))!.Steers);
            Assert.Equal(SteerInstructionState.Applied, applied.State);
            Assert.Equal(request.ExecutionContext.ActionId, applied.Application!.ResponseActionId);
            Assert.Equal(rig.Capture.ApprovedResponseAcknowledgment!.ActualActionId, applied.Application.ResponseActionId);
            Assert.Equal(temporary ? null : instruction, applied.Instruction);
            Assert.All(rig.Capture.ApprovedResponseSources, source => Assert.True(source.IsCompletedSuccessfully));
            Assert.False(continuation.IsCompleted);
            release.TrySetResult();
            await continuation.WaitAsync(TimeSpan.FromSeconds(5), token);
            var completed = rig.Service.CurrentCanonicalTask!;
            Assert.Equal(original.TaskId, completed.TaskId);
            Assert.Equal(original.ExecutionId, completed.ExecutionId);
            Assert.Equal(TaskExecutionLifecycle.Completed, completed.State);
            Assert.Null(Assert.Single(completed.Steers).Instruction);
            Assert.Single(completed.Attempts);
            Assert.Equal(1, rig.Client.Dispatches);
            Assert.Equal(0, rig.Workspace.Effects);
            if (temporary) Assert.Empty(rig.Conversations.Messages);
            else Assert.Single(rig.Conversations.Messages, value => value.Role == MessageRole.User);
        }
        finally
        {
            release.TrySetResult();
            await continuation.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        await rig.Tasks.CloseAndSuspendOriginalProducersAsync();
    }
}
