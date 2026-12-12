using System.IO;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Goal_canonical_turn_preserves_checkpoint_after_bounded_tool_slice()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: true);
        rig.Capture.AskDuringCapture = false;
        var root = Path.Combine(Path.GetTempPath(), "goal-canonical-slice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var model = rig.Provider.Model.Model with
            {
                Capabilities = new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }
            };
            var events = new List<ChatStreamEvent>();
            await foreach (var value in rig.Service.SendAsync(
                rig.Conversation,
                "@goal Create the file",
                model,
                EffortLevel.Medium,
                [],
                "controlled",
                "",
                DuoMode.Solo,
                root,
                null,
                null,
                null,
                token,
                generationOptions: new GenerationOptions(ActionLimit: 1),
                taskExecutionIntent: TaskRunExecutionIntent.CanonicalAgenticTask))
            {
                events.Add(value);
            }

            var task = rig.Service.CurrentCanonicalTask;
            Assert.NotNull(task);
            Assert.Equal(TaskExecutionLifecycle.Suspended, task!.State);
            Assert.Null(task.GoalCompletionEvidence);

            var availability = await rig.Tasks.GetOriginalRunControlAvailabilityAsync(task.TaskId, task.ExecutionId, token);
            Assert.True(availability.CanPause);
            Assert.NotNull(task.RecoveryObservation);
            Assert.DoesNotContain(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}