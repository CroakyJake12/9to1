using System.Reflection;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class TaskRunWorkspaceWriteReviewTests
{
    [Fact]
    public async Task A_later_native_change_set_failure_retains_the_earlier_effect_and_refuses_success_or_zero_effect_custody()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        const string firstAfter = "// Workspace source\nconst string EDIT_TARGET = \"first committed\";\n";
        const string secondBefore = "// Workspace source\nconst string SECOND = \"original\";\n";
        const string secondAfter = "// Workspace source\nconst string SECOND = \"reviewed replacement\";\n";
        const string externalWinner = "// Workspace source\nconst string SECOND = \"external winner\";\n";
        var secondPath = Path.Combine(rig.Project, "secondary.cs");
        await File.WriteAllTextAsync(secondPath, secondBefore, new UTF8Encoding(false), token);
        var call = new OllamaToolCall("apply_change_set", new Dictionary<string, JsonElement>
        {
            ["changes_json"] = JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new[]
            {
                new { path = "main.cs", content = firstAfter, expectedSha256 = WorkspaceToolOriginalDigest.Text(Rig.OriginalSource) },
                new { path = "secondary.cs", content = secondAfter, expectedSha256 = WorkspaceToolOriginalDigest.Text(secondBefore) }
            }))
        });
        var run = await rig.StartAsync(call, token);
        var review = await run.ReviewAsync(token);
        Assert.Equal(new[] { "main.cs", "secondary.cs" }, review.Files.Select(file => file.RelativePath));
        Assert.All(review.Files, file => Assert.True(file.Existed));
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Equal(secondBefore, await File.ReadAllTextAsync(secondPath, token));

        var changedAfterFirstCommit = false;
        rig.Policy.AfterNativeBoundary = boundary =>
        {
            // Existing-file native writes have one private stage and one final rename.
            // This observer runs AFTER the real final operation, never instead of it.
            if (boundary != 2) return;
            File.WriteAllText(secondPath, externalWinner, new UTF8Encoding(false));
            changedAfterFirstCommit = true;
        };
        var decision = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: true, token);
        Assert.Equal(TaskRunWorkspaceWriteReviewState.Approved, decision.State);
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => run.Execution.WaitAsync(TimeSpan.FromSeconds(20), token));
        rig.ObserveExpectedFailure(failure);
        rig.Policy.AfterNativeBoundary = null;
        Assert.True(changedAfterFirstCommit);
        Assert.True(run.Execution.IsFaulted);
        Assert.Equal(Encoding.UTF8.GetBytes(firstAfter), await File.ReadAllBytesAsync(rig.SourcePath, token));
        Assert.Equal(Encoding.UTF8.GetBytes(externalWinner), await File.ReadAllBytesAsync(secondPath, token));
        Assert.Equal(new[] { "main.cs", "secondary.cs" }, Directory.GetFiles(rig.Project)
            .Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));

        // Inspect the SAME runtime result and source-issued physical observation retained
        // by the real preparation. No public result/receipt is manufactured by the test.
        var runtime = PartialWriteOriginalField<Task<WorkspaceToolResult>>(run.Preparation, "OriginalRuntime");
        var runtimeResult = await runtime.WaitAsync(TimeSpan.FromSeconds(20), token);
        Assert.True(runtime.IsCompletedSuccessfully);
        Assert.False(runtimeResult.Activity.Succeeded);
        Assert.False(runtimeResult.OriginalEffectBodyCompleted);
        var runtimeFailure = Assert.IsType<AggregateException>(runtimeResult.OriginalRuntimeError);
        Assert.Contains("Original change-set apply and independent rollback failed", runtimeFailure.Message, StringComparison.Ordinal);
        Assert.Contains("reviewed file bytes or existence changed", runtimeFailure.ToString(), StringComparison.Ordinal);
        Assert.Contains("cannot be replayed or repurposed as rollback", runtimeFailure.ToString(), StringComparison.Ordinal);
        var outcome = PartialWriteOriginalField<WorkspaceToolPhysicalOutcome>(run.Preparation, "Outcome");
        var preparation = Assert.IsAssignableFrom<IWorkspaceToolActionPreparation>(run.Preparation);
        var invocation = Assert.IsAssignableFrom<IWorkspaceOriginalInvocation>(preparation.OriginalInvocation);
        Assert.True(((IWorkspaceOriginalInvocationSource)rig.Workspace).ValidateOriginalOutcome(invocation, outcome));
        Assert.Null(outcome.OriginalReceiptReference);
        Assert.False(outcome.KnownNoEffect);
        Assert.True(outcome.OutcomeUnknown);
        Assert.NotEmpty(outcome.OriginalErrors);
        var committed = Assert.Single(outcome.Effects);
        Assert.Equal(WorkspaceToolEffectKind.AtomicWrite, committed.Kind);
        Assert.Equal(rig.SourcePath, committed.CanonicalTarget);
        Assert.Equal(WorkspaceToolOriginalDigest.Text(firstAfter), committed.ContentOrRequestSha256);
        Assert.True(committed.Admitted);
        Assert.True(committed.EffectKnown);
        Assert.True(committed.TerminalOutcomeKnown);
        var current = await rig.CurrentAsync(token);
        var node = Assert.Single(current.Plan, value => value.ActionId == review.ActionId);
        Assert.Null(node.Acceptance);
        Assert.NotEqual(TaskPlanNodeState.Completed, node.State);
        Assert.Empty(rig.Policy.Grants);
        Assert.Equal(0, rig.Provider.ModelStarts);
    }

    private static T PartialWriteOriginalField<T>(object owner, string name) where T : class =>
        Assert.IsAssignableFrom<T>((owner.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.GetType().FullName, name)).GetValue(owner));
}
