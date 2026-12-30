using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>One batch scheduler for all chat modes. Only independent observations
/// may bypass a pending gate. Mutations run in order. Tool results always follow
/// the provider's call order, independent of their visible completion order.</summary>
internal static class ChatToolRound
{
    internal sealed record Completed(OllamaToolCall Call, WorkspaceToolResult Result)
    {
        internal OllamaToolTurn ToTurn() => new("tool", Result.Output, ToolName: Call.Name)
            { ToolCallId = Call.Id, SessionArtifact = Result.Activity.ArtifactPath };
    }

    internal static bool IsIndependent(string name) => name is NativeClock.ToolName or "ritz_system_info" or
        "tool_register_overview" or "tool_register_schema" or "tool_register_search";

    // Only a batch of isolated sandbox work and stateless observations has
    // provably separate file trees. Code Mode can invoke host tools, so it
    // never counts as an isolated sibling. No admission check is skipped.
    private static HashSet<string>? MutatingSessions(IReadOnlyList<OllamaToolCall> calls)
    {
        HashSet<string> writes = new(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (IsIndependent(call.Name) || call.Name is "sandbox_read_file" or "sandbox_list_files") continue;
            if (call.Name == "code_mode_execute" || PlatformToolRuntime.CapabilityFor(call.Name) != "dulche-sandbox")
                return null;
            writes.Add(DulcheSandboxProvider.SessionName(call));
        }
        return writes;
    }

    internal static async Task<Completed[]> RunAsync(IReadOnlyList<OllamaToolCall> calls,
        Func<OllamaToolCall, Task<WorkspaceToolResult>> dispatch, Func<Completed, Task> completed,
        bool allowParallel, CancellationToken token)
    {
        var ordered = new Completed[calls.Count];
        using var reads = new SemaphoreSlim(3, 3);
        var pending = new List<Task>();
        var previous = Task.CompletedTask;
        var writes = allowParallel ? MutatingSessions(calls) : null;
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            var independent = allowParallel && (IsIndependent(call.Name) || writes is not null &&
                call.Name is ("sandbox_read_file" or "sandbox_list_files") &&
                !writes.Contains(DulcheSandboxProvider.SessionName(call)));
            var work = RunOneAsync(i, independent ? Task.CompletedTask : previous, independent);
            pending.Add(work);
            if (!independent) previous = work;
        }
        await Task.WhenAll(pending).ConfigureAwait(false);
        return ordered;

        async Task RunOneAsync(int index, Task prerequisite, bool independent)
        {
            await prerequisite.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (independent) await reads.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var call = calls[index];
                var result = await dispatch(call).ConfigureAwait(false);
                ordered[index] = new Completed(call, result);
                await completed(ordered[index]).ConfigureAwait(false);
            }
            finally { if (independent) reads.Release(); }
        }
    }

    internal static async Task CheckpointAsync(IConversationBranchInvocation? branch, ChatMessage input,
        Guid operation, Guid reply, OllamaToolCall call, WorkspaceToolResult result, bool userVisible = true)
    {
        if (branch is null) return;
        if (branch is not IChatToolJournal journal || reply == Guid.Empty || result.Activity.IsRunning)
            throw new InvalidOperationException("The current branch cannot retain this tool receipt.");
        // This is a receipt, not a new execution. A Stop immediately after an
        // effect must not erase the fact that it completed.
        using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var activity = result.Activity with
        {
            Title = SensitiveTextRedactor.Redact(result.Activity.Title, 200),
            Detail = SensitiveTextRedactor.Redact(result.Activity.Detail, 1200),
            OutputExcerpt = ToolOutputArchive.JournalExcerpt(result.Activity.OutputExcerpt ?? result.Output,
                result.Activity.ArtifactPath),
            ArgumentSummary = SensitiveTextRedactor.Redact(result.Activity.ArgumentSummary ??
                JsonSerializer.Serialize(call.Arguments), 1024)
        };
        await journal.RecordAsync(input, operation, reply, call.Id, call.Name, activity, userVisible, flush.Token).ConfigureAwait(false);
    }

    // Output previews stay in the live transcript. Only the final receipt enters the journal.
    internal static Action<string>? Preview(OllamaToolCall call, Guid id, string basis, Action<ToolActivity>? publish)
    {
        if (publish is null) return null;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var title = call.Name.Replace('_', ' ');
        var arguments = SensitiveTextRedactor.Redact(JsonSerializer.Serialize(call.Arguments), 1024);
        return output => publish(new ToolActivity(id, title, "", false,
            System.Diagnostics.Stopwatch.GetElapsedTime(start), DateTimeOffset.UtcNow)
        {
            IsRunning = true, ArgumentSummary = arguments, PermissionBasis = basis,
            OutputExcerpt = SensitiveTextRedactor.Redact(output, 1200)
        });
    }

    internal static WorkspaceToolResult Trace(OllamaToolCall call, WorkspaceToolResult result, string basis,
        Guid? invocation = null)
    {
        var activity = result.Activity;
        return result with
        {
            Activity = activity with
            {
                Id = invocation ?? activity.Id, IsRunning = false,
                ArgumentSummary = SensitiveTextRedactor.Redact(JsonSerializer.Serialize(call.Arguments), 1024),
                PermissionBasis = basis, ExitCode = activity.ExitCode ?? result.OriginalProcessResult?.ExitCode,
                OutputExcerpt = activity.OutputExcerpt ?? SensitiveTextRedactor.Redact(result.Output, ToolOutputArchive.Excerpt)
            }
        };
    }
}

/// <summary>Implemented by the exact admitted branch. No re-executable command,
/// original question token or provider continuation is read back from this table.</summary>
public interface IChatToolJournal
{
    Task RecordAsync(ChatMessage input, Guid operation, Guid reply, string? callId,
        string name, ToolActivity activity, bool userVisible, CancellationToken token);
}
