using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class TaskRunWorkspaceWriteReviewTests
{
    [Theory]
    [InlineData("write_file")]
    [InlineData("replace_in_file")]
    [InlineData("apply_change_set")]
    public async Task Exact_Ask_review_precedes_actual_native_write_and_issues_only_its_own_receipt(string tool)
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var before = await File.ReadAllBytesAsync(rig.SourcePath, token);
        var call = Call(tool);
        var run = await rig.StartAsync(call, token);
        var review = await run.ReviewAsync(token);
        var file = Assert.Single(review.Files);
        Assert.True(review.CanRespond);
        Assert.False(run.Execution.IsCompleted);
        Assert.Equal(rig.Attempt.AttemptId, review.CanonicalTaskContext.AttemptId);
        Assert.Equal(run.Preparation.ActionId, review.ActionId);
        Assert.Equal(rig.Project, review.CanonicalWorkspaceRoot);
        Assert.Equal(WorkspaceToolOriginalDigest.Call(call), review.OriginalCallSha256);
        Assert.Equal(rig.Attempt.Lease.Owner, review.Owner);
        Assert.True(file.Existed);
        Assert.Equal("main.cs", file.RelativePath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(before)), file.BeforeSha256);
        Assert.Equal(before.LongLength, file.BeforeBytes);
        Assert.Equal(Rig.OriginalSource, file.BeforeText);
        Assert.False(file.BeforeHasUtf8Bom);
        Assert.Equal(before, await File.ReadAllBytesAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
        Assert.Equal(new[] { "main.cs" }, Directory.GetFiles(rig.Project).Select(Path.GetFileName));

        var decision = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: true, token);
        Assert.Equal(TaskRunWorkspaceWriteReviewState.Approved, decision.State);
        Assert.Equal(review.RequestId, decision.RequestId);
        var acknowledged = await run.AcknowledgeAsync(token);
        var result = await run.Execution;
        var actual = await File.ReadAllBytesAsync(rig.SourcePath, token);
        Assert.Equal(file.AfterText, Encoding.UTF8.GetString(actual));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(actual)), file.AfterSha256);
        Assert.Equal(actual.LongLength, file.AfterBytes);
        Assert.True(result.OriginalResult.OriginalEffectBodyCompleted);
        Assert.False(result.KnownNoEffect);
        Assert.NotNull(result.OwnerReceiptReference);
        var node = Assert.Single(acknowledged.Plan, value => value.ActionId == review.ActionId);
        Assert.Equal(TaskPlanNodeState.Completed, node.State);
        Assert.Equal(result.OwnerReceiptReference, node.Acceptance!.OwnerReceiptReference);
        Assert.Empty(rig.Policy.Grants);
        Assert.Equal(0, rig.Provider.ModelStarts);
        Assert.Null(await rig.Tasks.ReadOriginalTaskWorkspaceWriteReviewAsync(acknowledged.TaskId, acknowledged.ExecutionId, token));
    }

    [Fact]
    public async Task Denial_finishes_same_action_with_private_known_no_effect_and_no_reusable_permission()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        var decision = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: false, token);
        Assert.Equal(TaskRunWorkspaceWriteReviewState.Denied, decision.State);
        var acknowledged = await run.AcknowledgeAsync(token);
        var result = await run.Execution;
        Assert.True(run.Execution.IsCompletedSuccessfully);
        Assert.True(result.KnownNoEffect);
        Assert.Null(result.OwnerReceiptReference);
        Assert.False(result.OriginalResult.OriginalEffectBodyCompleted);
        Assert.False(result.OriginalResult.Activity.Succeeded);
        Assert.Equal("WORKSPACE_WRITE_REVIEW_DENIED", result.OriginalResult.Failure!.Code);
        var node = Assert.Single(acknowledged.Plan, value => value.ActionId == review.ActionId);
        Assert.Equal(TaskPlanNodeState.Failed, node.State);
        Assert.False(node.OriginalOperationOutcome!.RequestedOperationCompleted);
        Assert.Null(node.Acceptance);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Tools.ValidateOriginalResultAsync(run.Preparation,
            result with { KnownNoEffect = true }, token).AsTask());
    }

    [Fact]
    public async Task Pending_original_withdrawal_joins_native_source_and_records_zero_effect_without_a_runtime_body()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("replace_in_file"), token);
        var review = await run.ReviewAsync(token);
        run.Withdraw.Cancel();
        var result = await run.Execution.WaitAsync(TimeSpan.FromSeconds(20), token);
        Assert.True(run.Execution.IsCompletedSuccessfully);
        Assert.True(result.KnownNoEffect);
        Assert.Null(result.OwnerReceiptReference);
        Assert.Equal("WORKSPACE_WRITE_REVIEW_RETIRED", result.OriginalResult.Failure!.Code);
        var current = await rig.CurrentAsync(token);
        var node = Assert.Single(current.Plan, value => value.ActionId == review.ActionId);
        Assert.Equal(TaskPlanNodeState.Failed, node.State);
        Assert.False(node.OriginalOperationOutcome!.RequestedOperationCompleted);
        Assert.Null(node.Acceptance);
        Assert.Equal(TaskExecutionLifecycle.Suspended, current.State);
        Assert.Null(await rig.Tasks.ReadOriginalTaskWorkspaceWriteReviewAsync(current.TaskId, current.ExecutionId, token));
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
    }

    [Fact]
    public async Task Withdrawal_during_an_admitted_response_waits_for_actual_actor_read_then_returns_Retired_without_writing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = 0;
        rig.Actors.Read = async actualToken =>
        {
            if (Interlocked.Exchange(ref held, 1) == 0)
            {
                Assert.False(actualToken.CanBeCanceled); // Already admitted response owns and joins this exact read.
                entered.TrySetResult();
                await release.Task.WaitAsync(actualToken);
            }
            return rig.Actors.Current;
        };
        Task<TaskRunWorkspaceWriteDecision>? response = null;
        try
        {
            response = rig.Tools.RespondOriginalWorkspaceWriteReviewAsync(review, approve: true, token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            run.Withdraw.Cancel();
            Assert.False(response.IsCompleted);
            Assert.False(run.Execution.IsCompleted);
            Assert.Empty(rig.Policy.Grants);
            Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        }
        finally
        {
            release.TrySetResult();
            if (response is not null) await response.WaitAsync(TimeSpan.FromSeconds(20), CancellationToken.None);
            await run.Execution.WaitAsync(TimeSpan.FromSeconds(20), CancellationToken.None);
            rig.Actors.Read = null;
        }
        Assert.Equal(TaskRunWorkspaceWriteReviewState.Retired, (await response!).State);
        Assert.True(run.Execution.IsCompletedSuccessfully);
        Assert.True((await run.Execution).KnownNoEffect);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
    }

    [Fact]
    public async Task A_foreign_canceled_actor_source_remains_a_failure_when_the_original_review_also_withdraws()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = 0;
        rig.Actors.Read = async actualToken =>
        {
            if (Interlocked.Exchange(ref first, 1) == 0)
            {
                Assert.False(actualToken.CanBeCanceled);
                entered.TrySetResult();
                await release.Task.WaitAsync(actualToken);
                return await Task.FromCanceled<AuthenticatedResourceActor?>(foreign.Token);
            }
            return rig.Actors.Current;
        };
        Task<TaskRunWorkspaceWriteDecision>? response = null;
        Exception? responseFailure = null; Exception? executionFailure = null;
        try
        {
            response = rig.Tools.RespondOriginalWorkspaceWriteReviewAsync(review, approve: true, token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            run.Withdraw.Cancel();
            Assert.False(run.Execution.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            try { if (response is not null) await response.WaitAsync(TimeSpan.FromSeconds(20), CancellationToken.None); }
            catch (Exception error) { responseFailure = error; rig.ObserveExpectedFailure(error); }
            try { await run.Execution.WaitAsync(TimeSpan.FromSeconds(20), CancellationToken.None); }
            catch (Exception error) { executionFailure = error; rig.ObserveExpectedFailure(error); }
            rig.Actors.Read = null;
        }
        var canceled = Assert.IsAssignableFrom<OperationCanceledException>(responseFailure);
        Assert.Equal(foreign.Token, canceled.CancellationToken);
        var retained = Assert.IsType<AggregateException>(executionFailure);
        Assert.Contains(retained.Flatten().InnerExceptions,
            error => error is OperationCanceledException cause && cause.CancellationToken == foreign.Token);
        Assert.True(run.Execution.IsFaulted);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
        Assert.Null((await rig.CurrentAsync(token)).Plan.Single(value => value.ActionId == review.ActionId).Acceptance);
    }

    [Fact]
    public async Task Review_binds_actual_UTF8_bytes_and_BOM_without_hiding_encoding_changes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var bytes = new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encoding.UTF8.GetBytes(Rig.OriginalSource)).ToArray();
        await File.WriteAllBytesAsync(rig.SourcePath, bytes, token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        var file = Assert.Single(review.Files);
        Assert.True(file.Existed); Assert.True(file.BeforeHasUtf8Bom);
        Assert.Equal(bytes.LongLength, file.BeforeBytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), file.BeforeSha256);
        Assert.Equal(Rig.OriginalSource, file.BeforeText);
        Assert.Equal(Encoding.UTF8.GetByteCount(file.AfterText), file.AfterBytes);
        _ = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: false, token);
        await run.AcknowledgeAsync(token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(rig.SourcePath, token));
    }

    [Fact]
    public async Task A_new_file_is_reviewed_as_absent_then_created_by_the_original_native_nonreplace_writer()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var call = new OllamaToolCall("write_file", new Dictionary<string, JsonElement>
        {
            ["path"] = JsonSerializer.SerializeToElement("new.cs"),
            ["content"] = JsonSerializer.SerializeToElement("// Workspace source\n// reviewed create\n")
        });
        var run = await rig.StartAsync(call, token);
        var review = await run.ReviewAsync(token);
        var file = Assert.Single(review.Files);
        Assert.False(file.Existed); Assert.Null(file.BeforeSha256); Assert.Equal(0, file.BeforeBytes);
        Assert.False(File.Exists(Path.Combine(rig.Project, "new.cs")));
        _ = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: true, token);
        await run.AcknowledgeAsync(token);
        Assert.Equal(file.AfterText, await File.ReadAllTextAsync(Path.Combine(rig.Project, "new.cs"), token));
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changed_bytes_or_newly_created_target_refuse_the_stale_review_before_any_replacement(bool initiallyAbsent)
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        if (initiallyAbsent) File.Delete(rig.SourcePath);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        const string external = "preserve external winner\n";
        await File.WriteAllTextAsync(rig.SourcePath, external, token);
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: true, token));
        rig.ObserveExpectedFailure(refusal);
        var execution = await Assert.ThrowsAnyAsync<Exception>(() => run.Execution.WaitAsync(TimeSpan.FromSeconds(20), token));
        rig.ObserveExpectedFailure(execution);
        Assert.Contains("reviewed file bytes or existence changed", refusal.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(external, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
        Assert.Null((await rig.CurrentAsync(token)).Plan.Single(value => value.ActionId == review.ActionId).Acceptance);
    }

    [Fact]
    public async Task Explicit_central_denial_after_review_still_refuses_before_scope_grant_or_native_write()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        rig.Policy.DenyCapability = true;
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: true, token));
        rig.ObserveExpectedFailure(refusal);
        var execution = await Assert.ThrowsAnyAsync<Exception>(() => run.Execution.WaitAsync(TimeSpan.FromSeconds(20), token));
        rig.ObserveExpectedFailure(execution);
        Assert.Contains("explicitly denied", refusal.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
    }

    [Fact]
    public async Task Later_central_denial_overrides_the_per_action_grant_at_the_final_native_commit()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var review = await run.ReviewAsync(token);
        var deniedAfterStage = false;
        rig.Policy.AfterNativeBoundary = index =>
        {
            if (index != 1) return;
            Assert.Single(rig.Policy.Grants);
            Assert.StartsWith("task-workspace-write:", Assert.Single(rig.Policy.Grants), StringComparison.Ordinal);
            deniedAfterStage = true;
            rig.Policy.DenyCapability = true;
        };
        _ = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: true, token);
        var execution = await Assert.ThrowsAnyAsync<Exception>(() => run.Execution.WaitAsync(TimeSpan.FromSeconds(20), token));
        rig.ObserveExpectedFailure(execution);
        Assert.True(deniedAfterStage);
        Assert.Contains("explicitly denied", execution.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Empty(rig.Policy.Grants);
        Assert.Null((await rig.CurrentAsync(token)).Plan.Single(value => value.ActionId == review.ActionId).Acceptance);
    }
}
