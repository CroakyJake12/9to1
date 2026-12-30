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
            { ToolCallId = Call.Id };
    }

    internal static async Task<Completed[]> RunAsync(IReadOnlyList<OllamaToolCall> calls,
        Func<OllamaToolCall, Task<WorkspaceToolResult>> dispatch, Action<Completed> completed,
        bool allowParallel, CancellationToken token)
    {
        var ordered = new Completed[calls.Count];
        using var reads = new SemaphoreSlim(3, 3);
        var pending = new List<Task>();
        var previous = Task.CompletedTask;
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            var independent = allowParallel && call.Name is NativeClock.ToolName or "tool_register_overview"
                or "tool_register_schema" or "tool_register_search";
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
                completed(ordered[index]);
            }
            finally { if (independent) reads.Release(); }
        }
    }

    internal static WorkspaceToolResult Trace(OllamaToolCall call, WorkspaceToolResult result, string basis)
    {
        var activity = result.Activity;
        return result with
        {
            Activity = activity with
            {
                ArgumentSummary = SensitiveTextRedactor.Redact(JsonSerializer.Serialize(call.Arguments), 1024),
                PermissionBasis = basis, ExitCode = activity.ExitCode ?? result.OriginalProcessResult?.ExitCode,
                OutputExcerpt = activity.OutputExcerpt ?? SensitiveTextRedactor.Redact(result.Output, ToolOutputArchive.Excerpt)
            }
        };
    }
}
